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
        private static string NavigatorFolder => ImUI.RegisteredPanels.OfType<NavigatorPanel>().FirstOrDefault()?.Folder ?? AssetIndex.RootFolder;

        [ToolButton("Create Folder", OpensUI = true, Category = "Scene", Group = "Assets", Icon = nameof(Icon.Folder), Priority = 5,
            Validate = nameof(HasProject), Tooltip = "Create a folder in the Navigator's folder")]
        [ContextMenuButton("Create Folder", Sources = "navigator", Category = "Scene", Group = "Assets", Icon = nameof(Icon.Folder), Priority = 5,
            Validate = nameof(HasProject), Tooltip = "Create a folder in the Navigator's folder")]
        public static void CreateFolder() => AssetCreate.Folder(NavigatorFolder);

        [ToolButton("Create Material", OpensUI = true, Category = "Scene", Group = "Assets", Icon = nameof(Icon.Material), Priority = 10,
            Validate = nameof(HasProject), Tooltip = "Create a material in the Navigator's folder and open it in the Material Editor")]
        [ContextMenuButton("Create Material", Sources = "navigator", Category = "Scene", Group = "Assets", Icon = nameof(Icon.Material), Priority = 10,
            Validate = nameof(HasProject), Tooltip = "Create a material in the Navigator's folder and open it in the Material Editor")]
        public static void CreateMaterial() => AssetCreate.Material(NavigatorFolder);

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
        [ToolButton("Create Shader", OpensUI = true, Category = "Scene", Group = "Assets", Icon = nameof(Icon.ShaderFile), Priority = 10,
            Validate = nameof(HasProject), Tooltip = "Create a new shader.")]
        [ContextMenuButton("Create Shader", Sources = "navigator", Category = "Scene", Group = "Assets", Icon = nameof(Icon.ShaderFile), Priority = 10,
            Validate = nameof(HasProject), Tooltip = "Create a new shader.")]
        public static void CreateShader() => AssetCreate.Shader(NavigatorFolder);

        [ToolButton("Create Script", OpensUI = true, Category = "Scene", Group = "Assets", Icon = nameof(Icon.CSharpFile), Priority = 12,
            Validate = nameof(HasProject), Tooltip = "Create a C# script in the Navigator's folder: pick its base, interfaces and options")]
        [ContextMenuButton("Create Script", Sources = "navigator", Category = "Scene", Group = "Assets", Icon = nameof(Icon.CSharpFile), Priority = 12,
            Validate = nameof(HasProject), Tooltip = "Create a C# script in the Navigator's folder: pick its base, interfaces and options")]
        public static void CreateScript() => CreateScriptDialog.Open(NavigatorFolder);

        [MenuSeparator]
        [ToolButton("Create Scene", OpensUI = true, Category = "Scene", Group = "Assets", Icon = nameof(Icon.Scene), Priority = 28,
            Validate = nameof(HasProject), Tooltip = "Create an empty scene (.xcs) in the Navigator's folder")]
        [ContextMenuButton("Create Scene", Sources = "navigator", Category = "Scene", Group = "Assets", Icon = nameof(Icon.Scene), Priority = 28,
            Validate = nameof(HasProject), Tooltip = "Create an empty scene (.xcs) in the Navigator's folder")]
        public static void CreateScene() => AssetCreate.Scene(NavigatorFolder);

        [ToolButton("Create Archetype", OpensUI = true, Category = "Scene", Group = "Assets", Icon = nameof(Icon.Blocks), Priority = 30,
            Validate = nameof(HasProject), Tooltip = "Create an archetype in the Navigator's folder")]
        [ContextMenuButton("Create Archetype", Sources = "navigator", Category = "Scene", Group = "Assets", Icon = nameof(Icon.Blocks), Priority = 30,
            Validate = nameof(HasProject), Tooltip = "Create an archetype in the Navigator's folder")]
        public static void CreateObject() => AssetCreate.Archetype(NavigatorFolder);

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

        [ToolButton("Create Pipeline", OpensUI = true, Category = "Scene", Group = "Assets", Icon = nameof(Icon.Effects), Priority = 36,
            Validate = nameof(HasProject), Tooltip = "Create a render pipeline (.xgp) in the Navigator's folder")]
        [ContextMenuButton("Create Pipeline", Sources = "navigator", Category = "Scene", Group = "Assets", Icon = nameof(Icon.Effects), Priority = 36,
            Validate = nameof(HasProject), Tooltip = "Create a render pipeline (.xgp) in the Navigator's folder")]
        public static void CreatePipeline() => AssetCreate.Pipeline(NavigatorFolder);

        [ToolButton("Create Render Texture", OpensUI = true, Category = "Scene", Group = "Assets", Icon = nameof(Icon.Camera), Priority = 38,
            Validate = nameof(HasProject), Tooltip = "Create a render texture (.xcr) a camera can render into, in the Navigator's folder")]
        [ContextMenuButton("Create Render Texture", Sources = "navigator", Category = "Scene", Group = "Assets", Icon = nameof(Icon.Camera), Priority = 38,
            Validate = nameof(HasProject), Tooltip = "Create a render texture (.xcr) a camera can render into, in the Navigator's folder")]
        public static void CreateRenderTexture() => AssetCreate.RenderTexture(NavigatorFolder);

        [ToolButton("Create Mood", OpensUI = true, Category = "Scene", Group = "Assets", Icon = nameof(Icon.Lighting), Priority = 39,
            Validate = nameof(HasProject), Tooltip = "Create a mood (.xcl) that mood zones blend over render feature settings, in the Navigator's folder")]
        [ContextMenuButton("Create Mood", Sources = "navigator", Category = "Scene", Group = "Assets", Icon = nameof(Icon.Lighting), Priority = 39,
            Validate = nameof(HasProject), Tooltip = "Create a mood (.xcl) that mood zones blend over render feature settings, in the Navigator's folder")]
        public static void CreateMood() => AssetCreate.Mood(NavigatorFolder);

        [ToolButton("Create Dispatch Graph", OpensUI = true, Category = "Scene", Group = "Assets", Icon = nameof(Icon.Graph), Priority = 43,
            Validate = nameof(HasProject), Tooltip = "Create a Dispatch Graph (.xgx): the order functions run in, for the project or one scene, in the Navigator's folder")]
        [ContextMenuButton("Create Dispatch Graph", Sources = "navigator", Category = "Scene", Group = "Assets", Icon = nameof(Icon.Graph), Priority = 43,
            Validate = nameof(HasProject), Tooltip = "Create a Dispatch Graph (.xgx): the order functions run in, for the project or one scene, in the Navigator's folder")]
        public static void CreateDispatchGraph() => AssetCreate.DispatchGraph(NavigatorFolder);

        [ToolButton("Create Physics Material", OpensUI = true, Category = "Scene", Group = "Assets", Icon = nameof(Icon.Physics), Priority = 40,
            Validate = nameof(HasProject), Tooltip = "Create a physics material (.xcy): friction, bounce and density for colliders, in the Navigator's folder")]
        [ContextMenuButton("Create Physics Material", Sources = "navigator", Category = "Scene", Group = "Assets", Icon = nameof(Icon.Physics), Priority = 40,
            Validate = nameof(HasProject), Tooltip = "Create a physics material (.xcy): friction, bounce and density for colliders, in the Navigator's folder")]
        public static void CreatePhysicsMaterial() => AssetCreate.PhysicsMaterial(NavigatorFolder);

        [ToolButton("Edit Pipeline", OpensUI = true, Category = "Scene", Group = "Assets", Icon = nameof(Icon.Effects), Priority = 37,
            Validate = nameof(PipelineSelected), Tooltip = "Open the selected render pipeline in the Pipeline Editor")]
        [ContextMenuButton("Edit Pipeline", Sources = "navigator", Category = "Scene", Group = "Assets", Icon = nameof(Icon.Effects), Priority = 37,
            Validate = nameof(PipelineSelected), Tooltip = "Open the selected render pipeline in the Pipeline Editor")]
        public static void EditPipeline()
        {
            if (Selection.Objects.LastOrDefault() is AssetRef asset && PipelineAsset.IsPipeline(asset.Path))
                PipelineEditorPanel.Open(asset.Path);
        }

        [ToolValidator]
        public static ToolUsability PipelineSelected() =>
            Selection.Objects.LastOrDefault() is AssetRef asset && PipelineAsset.IsPipeline(asset.Path) ? ToolUsability.Usable : ToolUsability.Unusable;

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
            if (SelectedModel() is string model)
                AssetCreate.ArchetypeFromModel(model);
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
