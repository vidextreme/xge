// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;

namespace xgEditor.CoreCLR
{
    // The Control Profile Editor's Bindings menus: a binding row (Listen, Edit Path, Scheme, Interaction, Duplicate,
    // Copy/Paste, Move Up/Down, Move to Control, Reset to Defaults, Remove), a composite part row (Listen, Edit Path, Clear
    // Path, Copy Path) and the list itself (Add Binding, Add 2D/1D Composite, Paste Binding). Targets are the view, the
    // driver and a ControlBindingTarget.
    public sealed class ControlBindingsMenu : IContextMenuTool
    {
        private static readonly string[] _schemeLabels = { "Any", "Keyboard and Mouse", "Gamepad" };

        public string ContextMenuGroup => "Controls";

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.Usable;

        public ToolUsability OnContextMenu(ContextMenuContext context) =>
            context.Source is ControlProfileEditorView.BindingSource or ControlProfileEditorView.PartSource or ControlProfileEditorView.BindingsSource
            && context.Owner is ControlProfileEditorView && context.TryGet<ControlProfileDriver>(out _) && context.TryGet<ControlBindingTarget>(out _)
                ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public void OnContextMenuGUI(ContextMenu menu, ContextMenuContext context)
        {
            if (context.Owner is not ControlProfileEditorView view || context.Get<ControlProfileDriver>() is not { } driver
                || context.Get<ControlBindingTarget>() is not { } target)
                return;
            ControlEntry? entry = driver.Entry(target.Control);
            ControlBinding? binding = entry is not null && target.Index >= 0 && target.Index < entry.Bindings.Count ? entry.Bindings[target.Index] : null;
            switch (context.Source)
            {
                case ControlProfileEditorView.PartSource when binding is not null:
                    PartEntries(menu, view, driver, target, binding);
                    break;
                case ControlProfileEditorView.BindingSource when binding is not null:
                    BindingEntries(menu, view, driver, target, binding, entry!.Bindings.Count);
                    break;
                default:
                    ListEntries(menu, view, driver, target.Control);
                    break;
            }
        }

        private static void BindingEntries(ContextMenu menu, ControlProfileEditorView view, ControlProfileDriver driver, ControlBindingTarget target,
            ControlBinding binding, int count)
        {
            string control = target.Control;
            int index = target.Index;
            if (binding.IsComposite)
            {
                menu.Item("Expand All", Icon.Expand, () => view.SetAllFolded(false), tooltip: "Show the parts of every composite");
                menu.Item("Collapse All", Icon.Compact, () => view.SetAllFolded(true), tooltip: "Hide the parts of every composite");
            }
            else
            {
                menu.Item("Listen", Icon.Audio, () => view.Listen(control, index, -1), tooltip: "Fill the path from the next control you press");
                menu.Item("Edit Path", Icon.Link, () => view.EditPath(index, -1), tooltip: "Show the binding's Path card");
            }
            menu.Separator();
            ControlScheme scheme = binding.Scheme;
            List<ContextMenu.ListItem> schemes = new();
            for (int i = 0; i < _schemeLabels.Length; i++)
            {
                ControlScheme value = (ControlScheme)i;
                schemes.Add(new ContextMenu.ListItem(_schemeLabels[i], i == 2 ? Icon.Game : i == 1 ? Icon.Keyboard : Icon.Cards,
                    () => driver.Edit(control, index, b => b.Scheme = value), value != scheme, value == scheme ? "It uses this scheme" : null));
            }
            menu.List("Scheme", schemes);
            ControlInteraction interaction = binding.Interaction;
            List<ContextMenu.ListItem> interactions = new();
            foreach (ControlInteraction value in Enum.GetValues<ControlInteraction>())
                interactions.Add(new ContextMenu.ListItem(ControlProfileEditorView.InteractionLabel(value), Icon.Hand,
                    () => driver.Edit(control, index, b => b.Interaction = value), value != interaction, value == interaction ? "It uses this interaction" : null));
            menu.List("Interaction", interactions);
            menu.Separator();
            menu.Item("Duplicate", Icon.Duplicate, () => view.SelectBinding(driver.DuplicateBinding(control, index)), tooltip: "Add a copy below it", shortcut: "Ctrl+D", keywords: "clone");
            menu.Item("Copy Binding", Icon.Copy, () => ControlProfileEditorView.Copy(binding), tooltip: "Copy it to paste into this or another control", shortcut: "Ctrl+C");
            menu.Item("Paste Binding", Icon.Paste, () => view.Paste(control, index + 1), enabled: ControlProfileEditorView.Clipboard is not null,
                tooltip: ControlProfileEditorView.Clipboard is { } copied ? $"Insert {copied.DisplayName} below it (Ctrl+V)" : "Copy a binding first");
            menu.Item("Move Up", Icon.None, () => view.Move(control, index, -1), enabled: index > 0, tooltip: "Try it earlier when bindings tie");
            menu.Item("Move Down", Icon.None, () => view.Move(control, index, 1), enabled: index < count - 1, tooltip: "Try it later when bindings tie");
            List<ContextMenu.ListItem> controls = driver.ControlNames()
                .Where(name => name != control && !driver.IsOrphan(name))
                .Select(name => new ContextMenu.ListItem(name, Icon.Game, () => driver.MoveBindingTo(control, index, name), IconColor: AssetIndex.ControlProfileColor))
                .ToList();
            menu.List("Move to Control", controls);
            menu.Separator();
            IReadOnlyList<string> defaults = driver.DefaultsOf(control);
            if (defaults.Count > 0)
                menu.Item("Reset to Defaults", Icon.Sort, () => view.ResetToDefaults(control),
                    tooltip: $"Replace {control}'s bindings with its [Bind] defaults: {string.Join(", ", defaults)}");
            menu.Item("Remove", Icon.Trash, () => view.Remove(control, index), tooltip: "Remove the binding", shortcut: "Del");
        }

        private static void PartEntries(ContextMenu menu, ControlProfileEditorView view, ControlProfileDriver driver, ControlBindingTarget target, ControlBinding binding)
        {
            string control = target.Control;
            int index = target.Index;
            int part = target.Part;
            string path = part < binding.Parts.Length ? binding.Parts[part] : string.Empty;
            menu.Item("Listen", Icon.Audio, () => view.Listen(control, index, part), tooltip: "Fill this part from the next control you press");
            menu.Item("Edit Path", Icon.Link, () => view.EditPath(index, part), tooltip: "Show the part in the Path card");
            menu.Separator();
            menu.Item("Clear Path", Icon.Trash, () => driver.Edit(control, index, b => b.Parts[part] = string.Empty), enabled: path.Length > 0,
                tooltip: "Leave the part unbound");
            menu.Item("Copy Path", Icon.Copy, () => Gui.SetClipboard(path), enabled: path.Length > 0, tooltip: path.Length > 0 ? $"Copy \"{path}\"" : "The part has no path");
        }

        private static void ListEntries(ContextMenu menu, ControlProfileEditorView view, ControlProfileDriver driver, string control)
        {
            menu.Item("Add Binding", Icon.Plus, () => view.AddBinding(control), tooltip: "Add a binding and listen for the first input");
            menu.Item("Add 2D Composite", Icon.Move, () => view.AddComposite(control, true), tooltip: "Up, Down, Left and Right parts read as a 2D axis");
            menu.Item("Add 1D Composite", Icon.Split, () => view.AddComposite(control, false), tooltip: "Negative and Positive parts read as a 1D axis");
            menu.Separator();
            menu.Item("Paste Binding", Icon.Paste, () => view.Paste(control, -1), enabled: ControlProfileEditorView.Clipboard is not null,
                tooltip: ControlProfileEditorView.Clipboard is { } copied ? $"Add {copied.DisplayName} at the end (Ctrl+V)" : "Copy a binding first");
            if (driver.DefaultsOf(control).Count > 0)
                menu.Item("Reset to Defaults", Icon.Sort, () => view.ResetToDefaults(control), tooltip: $"Replace {control}'s bindings with its [Bind] defaults");
        }
    }

    // What a Bindings menu was opened on: a binding (Part -1), one of a composite's parts, or the list (Index -1).
    public sealed record ControlBindingTarget(string Control, int Index, int Part);
}
