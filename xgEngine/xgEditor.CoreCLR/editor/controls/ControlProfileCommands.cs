// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.editor;
using xg.imui;

namespace xgEditor.CoreCLR
{
    // Create Control Profile: the Scene > Assets button and Navigator background entry (in the Navigator's folder), and the
    // entry on a script that declares a [Controls] enum (the enum picked, in the script's folder).
    public sealed class ControlProfileCommands : IContextMenuTool
    {
        public string ContextMenuGroup => "Create";
        public int ContextMenuPriority => 45;

        [ToolButton("Create Control Profile", OpensUI = true, Category = "Scene", Group = "Assets", Icon = nameof(Icon.Game), Priority = 41,
            Validate = nameof(HasProject), Tooltip = "Create a control profile (.xcc): the bindings of a [Controls] enum, in the Navigator's folder")]
        [ContextMenuButton("Create Control Profile", Sources = "navigator", Category = "Scene", Group = "Assets", Icon = nameof(Icon.Game), Priority = 41,
            Validate = nameof(HasProject), Tooltip = "Create a control profile (.xcc): the bindings of a [Controls] enum, in the Navigator's folder")]
        public static void CreateControlProfile() => AssetCreate.ControlProfile(ImUI.RegisteredPanels.OfType<NavigatorPanel>().FirstOrDefault()?.Folder ?? AssetIndex.RootFolder);

        [ToolValidator]
        public static ToolUsability HasProject() => ProjectService.Assets is not null ? ToolUsability.Usable : ToolUsability.Unusable;

        public ToolUsability OnContextMenu(ContextMenuContext context) =>
            ScriptEnums(context).Count > 0 ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public void OnContextMenuGUI(ContextMenu menu, ContextMenuContext context)
        {
            AssetRef script = (AssetRef)context.Targets[0];
            string folder = script.Path.Contains('/') ? script.Path[..script.Path.LastIndexOf('/')] : AssetIndex.RootFolder;
            IReadOnlyList<ControlEnumInfo> enums = ScriptEnums(context);
            foreach (ControlEnumInfo controls in enums)
            {
                string label = enums.Count == 1 ? "Create Control Profile" : $"Create Control Profile for {controls.Name}";
                menu.Item(label, Icon.Game, () => AssetCreate.ControlProfile(folder, controls.FullName), ContextMenu.EntryType.Button, true);
            }
        }

        private static IReadOnlyList<ControlEnumInfo> ScriptEnums(ContextMenuContext context)
        {
            if (!context.Source.StartsWith("navigator.item", StringComparison.Ordinal) || context.Targets.Length != 1
                || context.Targets[0] is not AssetRef script || !script.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                || ProjectService.Assets is not { } assets)
                return Array.Empty<ControlEnumInfo>();
            return ControlEnums.DeclaredIn(assets.FullPath(script.Path));
        }
    }
}
