// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

namespace xg
{
    // Marks an enum as a set of control IDs, so the editor offers it when a Control Profile (.xcc) is created.
    // ControlProfile<T> itself works with any enum.
    [AttributeUsage(AttributeTargets.Enum, Inherited = false)]
    public sealed class ControlsAttribute : Attribute
    {
    }

    // Default bindings for a control ID, copied into a profile when the editor first adds the ID. Each path carries its
    // own type ("Keyboard/Space" is a button, "Gamepad/LeftStick" a 2D axis, "Composite/WASD" a 2D composite).
    [AttributeUsage(AttributeTargets.Field, Inherited = false)]
    public sealed class BindAttribute : Attribute
    {
        public BindAttribute(params string[] paths) => Paths = paths;

        public string[] Paths { get; }
    }

    // Earlier names of a control ID: a profile entry saved under one of them is renamed when the editor syncs it.
    [AttributeUsage(AttributeTargets.Field, Inherited = false)]
    public sealed class ControlFormerAttribute : Attribute
    {
        public ControlFormerAttribute(params string[] names) => Names = names;

        public string[] Names { get; }
    }
}
