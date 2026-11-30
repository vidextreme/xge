// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;

[assembly: ToolGroup("Scene", "Assets", Width = 170.0f, Priority = 10, Tooltip = "Create and edit assets")]

namespace xgEditor.CoreCLR
{
    // The Tools ribbon's Scene > Assets group: create a material in the Navigator's folder, or edit the selected one.
    public static partial class AssetCommands
    {
        [ToolButton("Create Material", OpensUI = true, Category = "Scene", Group = "Assets", Icon = nameof(Icon.Material), Priority = 10,
            Validate = nameof(HasProject), Tooltip = "Create a material in the Navigator's folder and open it in the Material Editor")]
        [ContextMenuButton("Create Material", Sources = "navigator", Category = "Scene", Group = "Assets", Icon = nameof(Icon.Material), Priority = 10,
            Validate = nameof(HasProject), Tooltip = "Create a material in the Navigator's folder and open it in the Material Editor")]
        public static void CreateMaterial()
        {
            NavigatorPanel? navigator = ImUI.RegisteredPanels.OfType<NavigatorPanel>().FirstOrDefault();
            string folder = navigator?.Folder ?? AssetIndex.RootFolder;            
            if (AssetTemplates.CreateMaterial(folder) is not string path)
                return;
            navigator?.RenameCreated(path, ()=> 
                {
                    Selection.Set(path);
                    MaterialEditorPanel.Open(path);
                });
        }

        [ToolButton("Edit Material", OpensUI = true, Category = "Scene", Group = "Assets", Icon = nameof(Icon.Material), Priority = 20,
            Validate = nameof(MaterialSelected), Tooltip = "Open the selected material in the Material Editor")]
        [ContextMenuButton("Edit Material", Sources = "navigator", Category = "Scene", Group = "Assets", Icon = nameof(Icon.Material), Priority = 20,
            Validate = nameof(MaterialSelected), Tooltip = "Open the selected material in the Material Editor")]
        public static void EditMaterial()
        {
            if (SelectedMaterial() is string path)
                MaterialEditorPanel.Open(path);
        }

        [MenuSeparator]
        [ToolButton("Create Shader", OpensUI = true, Category = "Scene", Group = "Assets", Icon = nameof(Icon.Code), Priority = 10,
            Validate = nameof(HasProject), Tooltip = "Create a new shader.")]
        [ContextMenuButton("Create Shader", Sources = "navigator", Category = "Scene", Group = "Assets", Icon = nameof(Icon.Code), Priority = 10,
            Validate = nameof(HasProject), Tooltip = "Create a new shader.")]
        public static void CreateShader()
        {
            NavigatorPanel? navigator = ImUI.RegisteredPanels.OfType<NavigatorPanel>().FirstOrDefault();
            string folder = navigator?.Folder ?? AssetIndex.RootFolder;
            if (AssetTemplates.CreateShader(folder) is not string path)
                return;
            navigator?.RenameCreated(path, () =>
            {
                Selection.Set(path);
                MaterialEditorPanel.Open(path);
            });
        }

        [MenuSeparator]
        [ToolButton("Create Scene", OpensUI = true, Category = "Scene", Group = "Assets", Icon = nameof(Icon.Scene), Priority = 28,
            Validate = nameof(HasProject), Tooltip = "Create an empty scene (.xcs) in the Navigator's folder")]
        [ContextMenuButton("Create Scene", Sources = "navigator", Category = "Scene", Group = "Assets", Icon = nameof(Icon.Scene), Priority = 28,
            Validate = nameof(HasProject), Tooltip = "Create an empty scene (.xcs) in the Navigator's folder")]
        public static void CreateScene()
        {
            NavigatorPanel? navigator = ImUI.RegisteredPanels.OfType<NavigatorPanel>().FirstOrDefault();
            string folder = navigator?.Folder ?? AssetIndex.RootFolder;
            if (AssetTemplates.CreateScene(folder) is not string path)
                return;
            navigator?.RenameCreated(path, () => Selection.Set(path));
        }

        [ToolButton("Create Archetype", OpensUI = true, Category = "Scene", Group = "Assets", Icon = nameof(Icon.Blocks), Priority = 30,
            Validate = nameof(HasProject), Tooltip = "Create an archetype in the Navigator's folder")]
        [ContextMenuButton("Create Archetype", Sources = "navigator", Category = "Scene", Group = "Assets", Icon = nameof(Icon.Blocks), Priority = 30,
            Validate = nameof(HasProject), Tooltip = "Create an archetype in the Navigator's folder")]
        public static void CreateObject()
        {
            NavigatorPanel? navigator = ImUI.RegisteredPanels.OfType<NavigatorPanel>().FirstOrDefault();
            string folder = navigator?.Folder ?? AssetIndex.RootFolder;
            if (AssetTemplates.CreateObject(folder) is not string path)
                return;
            navigator?.RenameCreated(path, () =>
            {
                Selection.Set(path);
                ArchetypeEditorPanel.Open(path);
            });
        }

        [ToolButton("Edit Archetype", OpensUI = true, Category = "Scene", Group = "Assets", Icon = nameof(Icon.Blocks), Priority = 35,
            Validate = nameof(ArchetypeSelected), Tooltip = "Open the selected archetype in the Archetype Editor")]
        [ContextMenuButton("Edit Archetype", Sources = "navigator", Category = "Scene", Group = "Assets", Icon = nameof(Icon.Blocks), Priority = 35,
            Validate = nameof(ArchetypeSelected), Tooltip = "Open the selected archetype in the Archetype Editor")]
        public static void EditObject()
        {
            if (Selection.Objects.LastOrDefault() is AssetRef asset && ArchetypeAsset.IsArchetype(asset.Path))
                ArchetypeEditorPanel.Open(asset.Path);
        }

        [ToolValidator]
        public static ToolUsability ArchetypeSelected() =>
            Selection.Objects.LastOrDefault() is AssetRef asset && ArchetypeAsset.IsArchetype(asset.Path) ? ToolUsability.Usable : ToolUsability.Unusable;

        [ToolButton("Edit Model", OpensUI = true, Category = "Scene", Group = "Assets", Icon = nameof(Icon.Mesh), Priority = 38,
            Validate = nameof(ModelSelected), Tooltip = "Open the selected model's import in the Model Editor")]
        [ContextMenuButton("Edit Model", Sources = "navigator", Category = "Scene", Group = "Assets", Icon = nameof(Icon.Mesh), Priority = 38,
            Validate = nameof(ModelSelected), Tooltip = "Open the selected model's import in the Model Editor")]
        public static void EditModel()
        {
            if (SelectedModel() is string model)
                ModelEditorPanel.Open(model);
        }

        [ToolButton("Archetype from Model", OpensUI = true, Category = "Scene", Group = "Assets", Icon = nameof(Icon.Blocks), Priority = 40,
            Validate = nameof(ModelSelected), Tooltip = "Create an archetype from the selected model, one Mesh Object per mesh")]
        [ContextMenuButton("Archetype from Model", Sources = "navigator", Category = "Scene", Group = "Assets", Icon = nameof(Icon.Blocks), Priority = 40,
            Validate = nameof(ModelSelected), Tooltip = "Create an archetype from the selected model, one Mesh Object per mesh")]
        public static void CreateArchetypeFromModel()
        {
            if (SelectedModel() is not string model || AssetTemplates.CreateArchetypeFromModel(model) is not string path)
                return;
            NavigatorPanel? navigator = ImUI.RegisteredPanels.OfType<NavigatorPanel>().FirstOrDefault();
            Debug.Log($"[Archetypes] Created {path} from {model}");
            void Opened()
            {
                Selection.Set(path);
                ArchetypeEditorPanel.Open(path);
            }
            if (navigator is not null)
                navigator.RenameCreated(path, Opened);
            else
                Opened();
        }

        [ToolValidator]
        public static ToolUsability ModelSelected() => SelectedModel() is not null ? ToolUsability.Usable : ToolUsability.Unusable;

        private static string? SelectedModel() =>
            Selection.Objects.LastOrDefault() is AssetRef asset && AssetIndex.KindOf(Path.GetExtension(asset.Path).TrimStart('.')) == AssetKind.Mesh
                && ProjectService.Assets?.Pipeline.CanImport(asset.Path) == true ? asset.Path : null;

        [ToolValidator]
        public static ToolUsability HasProject() => ProjectService.Assets is not null ? ToolUsability.Usable : ToolUsability.Unusable;

        [ToolValidator]
        public static ToolUsability MaterialSelected() => SelectedMaterial() is not null ? ToolUsability.Usable : ToolUsability.Unusable;

        private static string? SelectedMaterial() =>
            Selection.Objects.LastOrDefault() is AssetRef asset && MaterialAsset.IsMaterial(asset.Path) ? asset.Path : null;
    }
}
