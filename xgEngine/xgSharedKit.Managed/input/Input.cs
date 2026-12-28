// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
using System.Runtime.InteropServices;
using xg.math;

namespace xg
{
    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct InputGamepadData
    {
        public int DeviceId;
        public uint Buttons;
        public uint PreviousButtons;
        public fixed float Axes[(int)GamepadAxis.Count];
    }

    // Mirror of the native xg::InputState (xgInput.h): this frame's devices. Key bits are indexed by InputKey, mouse bits
    // by InputMouseButton.
    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct InputStateData
    {
        public const int KeyWords = 8;
        public const int MaxGamepads = 4;

        public uint Size;
        public InputStateFlags Flags;
        public ulong Frame;
        public fixed uint Keys[KeyWords];
        public fixed uint PreviousKeys[KeyWords];
        public float MouseX;
        public float MouseY;
        public float MouseDeltaX;
        public float MouseDeltaY;
        public float WheelX;
        public float WheelY;
        public uint MouseButtons;
        public uint PreviousMouseButtons;
        public int GamepadCount;
        public uint Reserved;
        public InputGamepadData Gamepad0;
        public InputGamepadData Gamepad1;
        public InputGamepadData Gamepad2;
        public InputGamepadData Gamepad3;

        public readonly bool KeyDown(InputKey key) => Bit(key, false);
        public readonly bool KeyWasDown(InputKey key) => Bit(key, true);
        public readonly bool MouseDown(InputMouseButton button) => (MouseButtons & (1u << (int)button)) != 0;
        public readonly bool MouseWasDown(InputMouseButton button) => (PreviousMouseButtons & (1u << (int)button)) != 0;

        public readonly InputGamepadData Gamepad(int slot) => slot switch
        {
            0 => Gamepad0,
            1 => Gamepad1,
            2 => Gamepad2,
            _ => Gamepad3,
        };

        public readonly bool GamepadConnected(int slot) => slot >= 0 && slot < MaxGamepads && Gamepad(slot).DeviceId != 0;

        public readonly bool AnyKeyPressed
        {
            get
            {
                for (int i = 0; i < KeyWords; i++)
                    if ((Keys[i] & ~PreviousKeys[i]) != 0)
                        return true;
                return false;
            }
        }

        // True when any button of that pad went down this frame.
        public readonly bool GamepadAnyPressed(int slot)
        {
            if (!GamepadConnected(slot))
                return false;
            InputGamepadData pad = Gamepad(slot);
            return (pad.Buttons & ~pad.PreviousButtons) != 0;
        }

        public readonly bool AnyPressed
        {
            get
            {
                if (AnyKeyPressed || (MouseButtons & ~PreviousMouseButtons) != 0)
                    return true;
                for (int slot = 0; slot < MaxGamepads; slot++)
                    if (GamepadAnyPressed(slot))
                        return true;
                return false;
            }
        }

        // A copy that holds only what one player owns: the pad in gamepad (-1 = every pad) and, unless keyboardMouse is
        // false, the keyboard and mouse.
        public readonly InputStateData Filtered(int gamepad, bool keyboardMouse)
        {
            InputStateData copy = this;
            if (gamepad >= 0)
            {
                if (gamepad != 0)
                    copy.Gamepad0 = default;
                if (gamepad != 1)
                    copy.Gamepad1 = default;
                if (gamepad != 2)
                    copy.Gamepad2 = default;
                if (gamepad != 3)
                    copy.Gamepad3 = default;
                copy.GamepadCount = copy.GamepadConnected(gamepad) ? 1 : 0;
            }
            if (!keyboardMouse)
            {
                for (int i = 0; i < KeyWords; i++)
                {
                    copy.Keys[i] = 0;
                    copy.PreviousKeys[i] = 0;
                }
                copy.MouseButtons = copy.PreviousMouseButtons = 0;
                copy.MouseDeltaX = copy.MouseDeltaY = copy.WheelX = copy.WheelY = 0.0f;
            }
            return copy;
        }

        public void SetGamepad(int slot, in InputGamepadData pad)
        {
            switch (slot)
            {
                case 0: Gamepad0 = pad; break;
                case 1: Gamepad1 = pad; break;
                case 2: Gamepad2 = pad; break;
                case 3: Gamepad3 = pad; break;
                default: return;
            }
            int count = 0;
            for (int i = 0; i < MaxGamepads; i++)
                if (GamepadConnected(i))
                    count++;
            GamepadCount = count;
        }

        public void SetKey(InputKey key, bool down)
        {
            int index = (int)key;
            if (index < 0 || index >= KeyWords * 32)
                return;
            fixed (uint* keys = Keys)
            {
                if (down)
                    keys[index >> 5] |= 1u << (index & 31);
                else
                    keys[index >> 5] &= ~(1u << (index & 31));
            }
        }

        // Starts the next frame the way the engine does: current bits become previous, deltas reset.
        public void NextFrame()
        {
            Frame++;
            fixed (uint* keys = Keys)
            fixed (uint* previous = PreviousKeys)
            {
                for (int i = 0; i < KeyWords; i++)
                    previous[i] = keys[i];
            }
            PreviousMouseButtons = MouseButtons;
            Gamepad0.PreviousButtons = Gamepad0.Buttons;
            Gamepad1.PreviousButtons = Gamepad1.Buttons;
            Gamepad2.PreviousButtons = Gamepad2.Buttons;
            Gamepad3.PreviousButtons = Gamepad3.Buttons;
            MouseDeltaX = MouseDeltaY = WheelX = WheelY = 0.0f;
        }

        private readonly bool Bit(InputKey key, bool previous)
        {
            int index = (int)key;
            if (index < 0 || index >= KeyWords * 32)
                return false;
            fixed (uint* keys = Keys)
            fixed (uint* old = PreviousKeys)
                return ((previous ? old : keys)[index >> 5] & (1u << (index & 31))) != 0;
        }
    }

    // The engine's per-frame device state (keyboard, mouse, up to four gamepads). Game code normally reads controls
    // through a ControlProfile; this is the raw layer under it.
    public static unsafe partial class Input
    {
        private const string NativeLib = "xgScriptNative";
        private static InputStateData _test;
        private static bool _hasTest;
        private static bool _checked;

        // This frame's state. Without an engine (tests) it is the state given to SetTestState, else empty.
        public static ref readonly InputStateData State
        {
            get
            {
                if (_hasTest || ScriptRuntime._enginePtr == 0)
                    return ref _test;
                InputStateData* state = XG_InputGetState(ScriptRuntime._enginePtr);
                if (state == null)
                    return ref _test;
                if (!_checked)
                {
                    _checked = true;
                    if (state->Size != (uint)sizeof(InputStateData))
                        Debug.LogError($"[Input] InputState layout mismatch: managed {sizeof(InputStateData)} bytes, native {state->Size} bytes");
                }
                return ref *state;
            }
        }

        // True while the editor has focus outside the Game view: controls read as released.
        public static bool GameBlocked => (State.Flags & InputStateFlags.GameBlocked) != 0;

        public static void SetGameBlocked(bool blocked)
        {
            if (ScriptRuntime._enginePtr != 0)
                XG_InputSetGameBlocked(ScriptRuntime._enginePtr, blocked ? 1 : 0);
        }

        public static void SetTestState(in InputStateData state)
        {
            _test = state;
            _hasTest = true;
        }

        public static void ClearTestState()
        {
            _test = default;
            _hasTest = false;
        }

        public static bool KeyDown(InputKey key) => State.KeyDown(key);
        public static bool KeyPressed(InputKey key) => State.KeyDown(key) && !State.KeyWasDown(key);
        public static bool KeyReleased(InputKey key) => !State.KeyDown(key) && State.KeyWasDown(key);
        public static bool MouseDown(InputMouseButton button) => State.MouseDown(button);
        public static Vector2 MousePosition => new(State.MouseX, State.MouseY);
        public static Vector2 MouseDelta => new(State.MouseDeltaX, State.MouseDeltaY);
        public static Vector2 MouseWheel => new(State.WheelX, State.WheelY);
        public static bool GamepadConnected(int slot) => State.GamepadConnected(slot);
        public static bool GamepadAnyPressed(int slot) => State.GamepadAnyPressed(slot);

        // What the UI Document on top may read: also what a modal one holds back from the game below it.
        internal static ref readonly InputStateData TopState
        {
            get
            {
                if (_hasTest || ScriptRuntime._enginePtr == 0)
                    return ref _test;
                InputStateData* state = XG_InputGetTopState(ScriptRuntime._enginePtr);
                return ref state == null ? ref _test : ref *state;
            }
        }

        // Any key, mouse or gamepad button went down this frame, for "press any key".
        public static bool AnyPressed => State.AnyPressed;

        // For "press a button to join": the first pad slot that had a button go down this frame and isn't in taken,
        // else -1. Slots stay with a pad until it disconnects.
        public static int JoinPressed(ReadOnlySpan<int> taken = default)
        {
            ref readonly InputStateData state = ref State;
            for (int slot = 0; slot < InputStateData.MaxGamepads; slot++)
                if (state.GamepadAnyPressed(slot) && !taken.Contains(slot))
                    return slot;
            return -1;
        }
        public static int GamepadCount => State.GamepadCount;

        [LibraryImport(NativeLib, EntryPoint = "XG_InputGetTopState")]
        private static partial InputStateData* XG_InputGetTopState(nint engine);

        [LibraryImport(NativeLib, EntryPoint = "XG_InputGetState")]
        private static partial InputStateData* XG_InputGetState(nint engine);

        [LibraryImport(NativeLib, EntryPoint = "XG_InputSetGameBlocked")]
        private static partial void XG_InputSetGameBlocked(nint engine, int blocked);
    }
}
