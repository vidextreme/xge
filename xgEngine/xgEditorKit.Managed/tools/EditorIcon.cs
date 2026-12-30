// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

namespace xg.editor
{
    // An editor icon chosen for an actor, a Hierarchy group or a dispatch group: a built-in Icon name
    // ("Camera") or a project-relative image path ("Assets/Icons/enemy.png"), and an optional "#RRGGBB" tint for built-in icons.
    public readonly record struct EditorIcon(string Name, string? Color);
}
