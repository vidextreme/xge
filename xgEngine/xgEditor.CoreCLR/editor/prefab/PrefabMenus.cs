// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // One overridden field of an instance, the target of the Inspector's field menu.
    public sealed record PrefabFieldTarget(PrefabInstance Instance, string Path, string Component, string Field);

    // Prefab entries shared by the Inspector's prefab bar menu and the Hierarchy's actor menu.
    public static class PrefabMenus
    {
        public const string BarSource = "inspector.prefab";
        public const string FieldSource = "inspector.prefabfield";

        // Opens a prefab in the Prefab Editor, or pings it in the Navigator when Alt is held.
        public static void OpenOrPing(string guid)
        {
            if (PrefabCache.PathOf(guid) is not string path)
                return;
            if ((Gui.KeyModifiers & KeyModifiers.Alt) != 0)
                Ping(path);
            else
                PrefabEditorPanel.Open(path);
        }

        public static void Ping(string path)
        {
            if (ImUI.RegisteredPanels.OfType<NavigatorPanel>().FirstOrDefault() is not { } navigator)
                return;
            navigator.Open();
            navigator.Focus();
            navigator.Reveal(path);
        }

        // Selects the prefab asset (the Inspector shows its Prefab view) and opens its folder in the Navigator.
        public static void SelectAsset(string path)
        {
            Selection.Set(new AssetRef(path));
            Ping(path);
            Debug.Log($"[Prefabs] Selected asset {path}");
        }

        public static void InstanceEntries(ContextMenu menu, PrefabInstance instance, ActorID actor)
        {
            string? path = PrefabCache.PathOf(instance.Guid);
            bool editable = !PlayMode.IsActive;
            bool root = instance.Root.Value == actor.Value;
            menu.Item("Open Prefab", Icon.Prefab, () => PrefabEditorPanel.Open(path!), enabled: path is not null, tooltip: $"Edit {instance.Name} in the Prefab Editor");
            menu.Item("Select Prefab Asset", Icon.Project, () => SelectAsset(path!), enabled: path is not null, tooltip: "Select the .xcf and show it in the Navigator");
            if (!root)
                menu.Item("Select Instance Root", Icon.Hierarchy, () => Selection.Set(instance.Root), tooltip: $"Select {ActorTree.GetName(instance.Root)}");
            menu.Separator();
            List<PrefabOverride> overrides = instance.Overrides.ToList();
            string? none = overrides.Count == 0 ? "The instance has no overrides" : !editable ? "Not during play" : null;
            foreach (string guid in PrefabInstances.ApplyTargets(instance))
            {
                List<PrefabOverride> applicable = overrides.Where(o => PrefabInstances.ApplyBlockedReason(instance, o, guid) is null).ToList();
                string name = PrefabCache.NameOf(guid);
                string tooltip = none ?? (applicable.Count == 0 ? $"None of the overrides can go into {name}"
                    : applicable.Count < overrides.Count ? $"Write {applicable.Count} of {overrides.Count} overrides into {name}; the rest can't go there"
                    : $"Write every override into {name}; every instance of it gets them");
                menu.Item($"Apply All to {name}", Icon.Save, () => PrefabInstances.Apply(instance, applicable, guid), enabled: none is null && applicable.Count > 0, tooltip: tooltip);
            }
            menu.Item("Revert All Overrides", Icon.Rotate, () => PrefabInstances.RevertAll(instance), enabled: none is null, tooltip: none ?? $"Drop all {overrides.Count} override(s)");
            menu.Separator();
            menu.Item("Save as Variant...", Icon.Prefab, () => PrefabCreate.SaveAsVariant(instance), enabled: editable,
                tooltip: editable ? "Make a variant from this instance's overrides and link the instance to it" : "Not during play");
            menu.Item("Unpack Prefab", Icon.Dismount, () => PrefabInstances.Unpack(instance), enabled: editable && root,
                tooltip: !editable ? "Not during play" : root ? "Turn the instance into plain scene actors" : "Unpack from the instance root");
        }
    }

    // The ⋯ menu of the Inspector's prefab bar (targets: the shown actor).
    public sealed class PrefabBarMenu : IContextMenuTool
    {
        public string ContextMenuGroup => "Prefab";
        public int ContextMenuPriority => 0;

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.NotApplicable;

        public ToolUsability OnContextMenu(ContextMenuContext context) =>
            context.Source == PrefabMenus.BarSource && context.Targets.FirstOrDefault() is ActorID actor && PrefabInstances.Of(actor) is not null
                ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public void OnContextMenuGUI(ContextMenu menu, ContextMenuContext context)
        {
            if (context.Targets.FirstOrDefault() is ActorID actor && PrefabInstances.Of(actor) is { } instance)
                PrefabMenus.InstanceEntries(menu, instance, actor);
        }
    }

    // The menu of an overridden field (right-click on the row or its ◆): the chain of values, Revert, Apply to each
    // prefab of the chain.
    public sealed class PrefabFieldMenu : IContextMenuTool
    {
        private const float LineHeight = 18.0f;

        public string ContextMenuGroup => "Prefab";
        public int ContextMenuPriority => 0;

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.NotApplicable;

        public ToolUsability OnContextMenu(ContextMenuContext context) =>
            context.Source == PrefabMenus.FieldSource && context.Targets.FirstOrDefault() is PrefabFieldTarget ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public void OnContextMenuGUI(ContextMenu menu, ContextMenuContext context)
        {
            if (context.Targets.FirstOrDefault() is not PrefabFieldTarget target)
                return;
            PrefabInstance instance = target.Instance;
            IReadOnlyList<PrefabFieldValue> chain = instance.Current.Chain(target.Path, target.Component, target.Field);
            string field = target.Field;
            menu.Custom(LineHeight * (chain.Count + 1) + 4.0f, (draw, rect) =>
            {
                float y = rect.min.y + 2.0f;
                using (Gui.Font(FontStyle.Bold))
                    draw.Text(new Vector2(rect.min.x + 8.0f, y), Style.Color(StyleColor.Text), SerializedProperty.Nicify(field));
                foreach (PrefabFieldValue value in chain)
                {
                    y += LineHeight;
                    Color32 color = PrefabStyle.Of(value.Layer);
                    draw.CircleFilled(new Vector2(rect.min.x + 12.0f, y + LineHeight * 0.5f - 1.0f), 3.0f, color);
                    string layer = value.Layer == PrefabLayer.Instance ? "Here" : PrefabCache.NameOf(value.Prefab);
                    draw.Text(new Vector2(rect.min.x + 22.0f, y), Style.Color(StyleColor.TextDim), $"{layer}: {PrefabStyle.ValueText(value.Value)}");
                }
            });
            menu.Separator();
            bool editable = !PlayMode.IsActive;
            Func<PrefabOverride, bool> match = PrefabInstances.FieldMatch(target.Path, target.Component, target.Field);
            List<PrefabOverride> entries = instance.Overrides.Where(match).ToList();
            menu.Item("Revert", Icon.Rotate, () => PrefabInstances.Revert(instance, match), enabled: editable && entries.Count > 0,
                tooltip: editable ? "Go back to the prefab's value" : "Not during play");
            foreach (string guid in PrefabInstances.ApplyTargets(instance))
            {
                string? why = !editable ? "Not during play" : entries.Select(e => PrefabInstances.ApplyBlockedReason(instance, e, guid)).FirstOrDefault(r => r is not null);
                menu.Item($"Apply to {PrefabCache.NameOf(guid)}", Icon.Save, () => PrefabInstances.Apply(instance, entries, guid), enabled: why is null && entries.Count > 0,
                    tooltip: why ?? "Write this value into the prefab; every instance gets it");
            }
        }
    }

    // A component of an actor in the Prefab Editor (Type is null when the type isn't loaded).
    public sealed record PrefabEditorComponentTarget(PrefabEditorDriver Driver, string Path, string Component, Type? Type);

    // A field of an actor in the Prefab Editor.
    public sealed record PrefabEditorFieldTarget(PrefabEditorDriver Driver, string Path, string Component, string Field);

    // The Prefab Editor's component menu (card ⋮ or header right-click): Move Up/Down, Open Script, Remove Component.
    public sealed class PrefabEditorComponentMenu : IContextMenuTool
    {
        public const string Source = "prefabeditor.component";

        public string ContextMenuGroup => "Prefab";
        public int ContextMenuPriority => 0;

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.NotApplicable;

        public ToolUsability OnContextMenu(ContextMenuContext context) =>
            context.Source == Source && context.Targets.FirstOrDefault() is PrefabEditorComponentTarget ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public void OnContextMenuGUI(ContextMenu menu, ContextMenuContext context)
        {
            if (context.Targets.FirstOrDefault() is not PrefabEditorComponentTarget target)
                return;
            PrefabEditorDriver driver = target.Driver;
            List<SceneComponentAsset> components = driver.Resolved.Find(target.Path)?.Actor.Components ?? new List<SceneComponentAsset>();
            int index = components.FindIndex(c => string.Equals(c.Id, target.Component, StringComparison.OrdinalIgnoreCase));
            menu.Item("Move Up", Icon.Sort, () => driver.MoveComponent(target.Path, target.Component, -1), enabled: index > 0,
                tooltip: index > 0 ? "Show and save it one place earlier" : "Already first");
            menu.Item("Move Down", Icon.Sort, () => driver.MoveComponent(target.Path, target.Component, 1), enabled: index >= 0 && index < components.Count - 1,
                tooltip: index >= 0 && index < components.Count - 1 ? "Show and save it one place later" : "Already last");
            menu.Separator();
            ScriptLocator.ScriptFile? script = target.Type is not null ? ScriptLocator.Find(target.Type) : null;
            menu.Item("Open Script", Icon.Code, () =>
            {
                if (script is { } file)
                    ScriptEditor.Open(file.FullPath, file.Line);
            }, enabled: script is not null, tooltip: script is { } found ? $"Opens {Path.GetFileName(found.FullPath)} in the script editor" : "Only project components have a script to open");
            menu.Separator();
            menu.Item("Remove Component", Icon.Trash, () => driver.RemoveComponent(target.Path, target.Component),
                tooltip: driver.Draft.IsVariant ? "Remove it in this variant (Revert brings it back)" : "Remove it from the prefab");
        }
    }

    // The Prefab Editor's field menu (right-click a field row): Parameter, Locked, Revert.
    public sealed class PrefabEditorFieldMenu : IContextMenuTool
    {
        public const string Source = "prefabeditor.field";

        public string ContextMenuGroup => "Prefab";
        public int ContextMenuPriority => 0;

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.NotApplicable;

        public ToolUsability OnContextMenu(ContextMenuContext context) =>
            context.Source == Source && context.Targets.FirstOrDefault() is PrefabEditorFieldTarget ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public void OnContextMenuGUI(ContextMenu menu, ContextMenuContext context)
        {
            if (context.Targets.FirstOrDefault() is not PrefabEditorFieldTarget t)
                return;
            PrefabEditorDriver driver = t.Driver;
            bool parameter = driver.IsParameter(t.Path, t.Component, t.Field);
            bool locked = driver.IsLocked(t.Path, t.Component, t.Field);
            menu.Item(parameter ? "Remove Parameter" : "Make Parameter", Icon.Star, () => driver.SetParameter(t.Path, t.Component, t.Field, !parameter),
                tooltip: "Parameters show first on every instance");
            menu.Item(locked ? "Unlock" : "Lock", locked ? Icon.Unlock : Icon.Lock, () => driver.SetLocked(t.Path, t.Component, t.Field, !locked),
                tooltip: "Instances and variants can't change a locked field");
            bool overrides = driver.Overrides(t.Path, t.Component, t.Field);
            menu.Separator();
            menu.Item("Revert", Icon.Rotate, () => driver.RevertField(t.Path, t.Component, t.Field), enabled: overrides,
                tooltip: overrides ? "Go back to the value below this prefab" : "This prefab doesn't change the value");
        }
    }
}
