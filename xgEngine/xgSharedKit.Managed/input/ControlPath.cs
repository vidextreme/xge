// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
using xg.math;

namespace xg
{
    // How a binding reads its device. Composites combine several button paths into one axis.
    public enum ControlBindingType : byte
    {
        Button,
        Axis1D,
        Axis2D,
        Composite2D,
        Composite1D,
    }

    public enum ControlDevice : byte
    {
        None,
        Keyboard,
        Mouse,
        Gamepad,
    }

    // A parsed "Device/Control" path: "Keyboard/Space", "Mouse/Left", "Mouse/Delta", "Gamepad/South",
    // "Gamepad/LeftStick", "Gamepad/LeftTrigger". Gamepad paths read every connected pad and keep the strongest.
    public readonly struct ControlPath : IEquatable<ControlPath>
    {
        private enum MouseControl : byte { Delta = 100, Scroll, ScrollY, ScrollX }
        private enum StickControl : byte { LeftStick = 100, RightStick, LeftStickX, LeftStickY, RightStickX, RightStickY }

        public readonly ControlDevice Device;
        public readonly ControlBindingType Type;
        private readonly int _control;

        private ControlPath(ControlDevice device, ControlBindingType type, int control)
        {
            Device = device;
            Type = type;
            _control = control;
        }

        public bool IsValid => Device != ControlDevice.None;

        public static readonly string[] Composite2DParts = { "Up", "Down", "Left", "Right" };
        public static readonly string[] Composite1DParts = { "Negative", "Positive" };

        // The parts a "Composite/<name>" shortcut expands to (Up, Down, Left, Right), or null.
        public static string[]? CompositeShortcut(string path)
        {
            switch (path.Trim().ToLowerInvariant())
            {
                case "composite/wasd": return new[] { "Keyboard/W", "Keyboard/S", "Keyboard/A", "Keyboard/D" };
                case "composite/arrows": return new[] { "Keyboard/Up", "Keyboard/Down", "Keyboard/Left", "Keyboard/Right" };
                case "composite/dpad": return new[] { "Gamepad/DpadUp", "Gamepad/DpadDown", "Gamepad/DpadLeft", "Gamepad/DpadRight" };
                default: return null;
            }
        }

        public static bool TryParse(string? text, out ControlPath path)
        {
            path = default;
            if (string.IsNullOrWhiteSpace(text))
                return false;
            int slash = text.IndexOf('/');
            if (slash <= 0 || slash == text.Length - 1)
                return false;
            string device = text[..slash].Trim();
            string control = text[(slash + 1)..].Trim();
            if (device.Equals("Keyboard", StringComparison.OrdinalIgnoreCase))
            {
                if (!Enum.TryParse(control, true, out InputKey key) || key == InputKey.None || key == InputKey.Count)
                    return false;
                path = new ControlPath(ControlDevice.Keyboard, ControlBindingType.Button, (int)key);
                return true;
            }
            if (device.Equals("Mouse", StringComparison.OrdinalIgnoreCase))
            {
                if (Enum.TryParse(control, true, out MouseControl mouse) && Enum.IsDefined(mouse))
                {
                    var type = mouse == MouseControl.Delta || mouse == MouseControl.Scroll ? ControlBindingType.Axis2D : ControlBindingType.Axis1D;
                    path = new ControlPath(ControlDevice.Mouse, type, (int)mouse);
                    return true;
                }
                if (!Enum.TryParse(control, true, out InputMouseButton button) || !Enum.IsDefined(button))
                    return false;
                path = new ControlPath(ControlDevice.Mouse, ControlBindingType.Button, (int)button);
                return true;
            }
            if (device.Equals("Gamepad", StringComparison.OrdinalIgnoreCase))
            {
                if (Enum.TryParse(control, true, out StickControl stick) && Enum.IsDefined(stick))
                {
                    var type = stick <= StickControl.RightStick ? ControlBindingType.Axis2D : ControlBindingType.Axis1D;
                    path = new ControlPath(ControlDevice.Gamepad, type, (int)stick);
                    return true;
                }
                if (control.Equals("LeftTrigger", StringComparison.OrdinalIgnoreCase) || control.Equals("RightTrigger", StringComparison.OrdinalIgnoreCase))
                {
                    var axis = control.StartsWith("L", StringComparison.OrdinalIgnoreCase) ? GamepadAxis.LeftTrigger : GamepadAxis.RightTrigger;
                    path = new ControlPath(ControlDevice.Gamepad, ControlBindingType.Axis1D, (int)axis);
                    return true;
                }
                if (!Enum.TryParse(control, true, out GamepadButton padButton) || !Enum.IsDefined(padButton) || padButton == GamepadButton.Count)
                    return false;
                path = new ControlPath(ControlDevice.Gamepad, ControlBindingType.Button, 200 + (int)padButton);
                return true;
            }
            return false;
        }

        // The binding type a path implies: Button, Axis1D or Axis2D, or Composite2D for a "Composite/..." shortcut.
        public static ControlBindingType InferType(string? text)
        {
            if (text is not null && CompositeShortcut(text) is not null)
                return ControlBindingType.Composite2D;
            return TryParse(text, out ControlPath path) ? path.Type : ControlBindingType.Button;
        }

        // Reads the control: buttons give 0 or 1 in X, 1D axes X, 2D axes X and Y (up is +Y, also for sticks).
        public unsafe Vector2 Read(in InputStateData state, bool previous = false)
        {
            switch (Device)
            {
                case ControlDevice.Keyboard:
                    return new Vector2((previous ? state.KeyWasDown((InputKey)_control) : state.KeyDown((InputKey)_control)) ? 1.0f : 0.0f, 0.0f);
                case ControlDevice.Mouse:
                    if (Type == ControlBindingType.Button)
                    {
                        var button = (InputMouseButton)_control;
                        return new Vector2((previous ? state.MouseWasDown(button) : state.MouseDown(button)) ? 1.0f : 0.0f, 0.0f);
                    }
                    if (previous)
                        return default;
                    return (MouseControl)_control switch
                    {
                        MouseControl.Delta => new Vector2(state.MouseDeltaX, -state.MouseDeltaY),
                        MouseControl.Scroll => new Vector2(state.WheelX, state.WheelY),
                        MouseControl.ScrollY => new Vector2(state.WheelY, 0.0f),
                        _ => new Vector2(state.WheelX, 0.0f),
                    };
                case ControlDevice.Gamepad:
                {
                    Vector2 best = default;
                    float bestLength = 0.0f;
                    for (int slot = 0; slot < InputStateData.MaxGamepads; slot++)
                    {
                        InputGamepadData pad = state.Gamepad(slot);
                        if (pad.DeviceId == 0)
                            continue;
                        Vector2 value = ReadPad(pad, previous);
                        float length = MathF.Abs(value.x) + MathF.Abs(value.y);
                        if (length > bestLength)
                        {
                            best = value;
                            bestLength = length;
                        }
                    }
                    return best;
                }
                default:
                    return default;
            }
        }

        private unsafe Vector2 ReadPad(in InputGamepadData pad, bool previous)
        {
            if (_control >= 200)
            {
                uint bits = previous ? pad.PreviousButtons : pad.Buttons;
                return new Vector2((bits & (1u << (_control - 200))) != 0 ? 1.0f : 0.0f, 0.0f);
            }
            if (previous)
                return default;
            fixed (float* axes = pad.Axes)
            {
                if (_control < 100)
                    return new Vector2(axes[_control], 0.0f);
                return (StickControl)_control switch
                {
                    StickControl.LeftStick => new Vector2(axes[(int)GamepadAxis.LeftX], -axes[(int)GamepadAxis.LeftY]),
                    StickControl.RightStick => new Vector2(axes[(int)GamepadAxis.RightX], -axes[(int)GamepadAxis.RightY]),
                    StickControl.LeftStickX => new Vector2(axes[(int)GamepadAxis.LeftX], 0.0f),
                    StickControl.LeftStickY => new Vector2(-axes[(int)GamepadAxis.LeftY], 0.0f),
                    StickControl.RightStickX => new Vector2(axes[(int)GamepadAxis.RightX], 0.0f),
                    _ => new Vector2(-axes[(int)GamepadAxis.RightY], 0.0f),
                };
            }
        }

        public override string ToString()
        {
            switch (Device)
            {
                case ControlDevice.Keyboard: return "Keyboard/" + (InputKey)_control;
                case ControlDevice.Mouse: return "Mouse/" + (Type == ControlBindingType.Button ? ((InputMouseButton)_control).ToString() : ((MouseControl)_control).ToString());
                case ControlDevice.Gamepad:
                    if (_control >= 200)
                        return "Gamepad/" + (GamepadButton)(_control - 200);
                    if (_control >= 100)
                        return "Gamepad/" + (StickControl)_control;
                    return "Gamepad/" + (GamepadAxis)_control;
                default: return string.Empty;
            }
        }

        // Every path a device offers, for pickers.
        public static IEnumerable<string> All()
        {
            foreach (InputKey key in Enum.GetValues<InputKey>())
                if (key != InputKey.None && key != InputKey.Count)
                    yield return "Keyboard/" + key;
            foreach (InputMouseButton button in Enum.GetValues<InputMouseButton>())
                yield return "Mouse/" + button;
            foreach (MouseControl control in Enum.GetValues<MouseControl>())
                yield return "Mouse/" + control;
            foreach (GamepadButton button in Enum.GetValues<GamepadButton>())
                if (button != GamepadButton.Count)
                    yield return "Gamepad/" + button;
            foreach (StickControl stick in Enum.GetValues<StickControl>())
                yield return "Gamepad/" + stick;
            yield return "Gamepad/LeftTrigger";
            yield return "Gamepad/RightTrigger";
        }

        public bool Equals(ControlPath other) => Device == other.Device && Type == other.Type && _control == other._control;
        public override bool Equals(object? obj) => obj is ControlPath other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Device, Type, _control);
    }
}
