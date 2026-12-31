// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // What the Create dialog makes: Title ("Create Material"), the dim line under it (where it goes), the suggested name
    // and a read-only extension, plus delegates for the preview (48 px square), validation (null = fine) and the creation
    // itself (null = done, otherwise the error to show).
    public sealed class CreateRequest
    {
        public string Title { get; init; } = "Create";
        public string Context { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public string Extension { get; init; } = string.Empty;
        public Action<Painter, Rect>? DrawPreview { get; init; }
        public Func<string, string?>? Validate { get; init; }
        // Extra rows under the name (returns true when a value changed, which validates again).
        public Func<bool>? DrawExtra { get; init; }
        public required Func<string, string?> Commit { get; init; }
        // See NameDialogContent.
        public string? CommitLabel { get; init; }
        public Func<string>? Suggest { get; init; }
        public Func<bool>? DrawBelow { get; init; }
        public Func<bool>? HoldsKeys { get; init; }
    }

    // The editor's Create dialog, the one way to make anything with a name: it asks for the name, validates it while the
    // user types, and runs Commit only on Create. Cancel creates nothing. The shell draws it every frame.
    public static class CreateDialog
    {
        private static readonly NameDialog _dialog = new("xg_create", "Create", true);

        public static bool IsOpen => _dialog.IsOpen;

        // Opens after delayFrames frames (a context menu closing in the same frame would close a modal opened with it).
        public static void Open(CreateRequest request, int delayFrames = 2) => _dialog.Open(() => new NameDialogContent(request.Title, request.Context,
            request.Name, request.Extension, request.DrawPreview, request.Validate, request.Commit, request.DrawExtra)
        {
            CommitLabel = request.CommitLabel,
            Suggest = request.Suggest,
            DrawBelow = request.DrawBelow,
            HoldsKeys = request.HoldsKeys,
        }, delayFrames);

        public static void OnGUI() => _dialog.OnGUI();

        // The suggested name, or "name 1", "name 2"... when it's taken.
        public static string FreeName(string name, Func<string, bool> taken)
        {
            string candidate = name;
            for (int i = 1; taken(candidate); i++)
                candidate = $"{name} {i}";
            return candidate;
        }

        // Test hook (XG_UI_TEST_CREATE): types a name, logs the inline error, or answers (true = Create).
        public static void HookType(string name) => _dialog.HookName = name;
        public static void HookAnswer(bool create) => _dialog.HookAnswer = create;
        public static void HookLog() => Debug.Log($"[Debug] Create dialog: {(IsOpen ? "open" : "closed")}, error {_dialog.Error ?? "none"}");
    }

    // The Create dialog for asset files and folders.
    public static class AssetCreate
    {
        // Asks for a name in a project folder ("Assets/..."). create gets the folder and the file name with its extension
        // and returns the new asset's path (null = failed); created then runs after the asset is selected and shown.
        // drawExtra adds rows under the name (true = changed) and validateExtra checks them. select = false leaves the
        // selection as it is (an asset made for a field of what is selected).
        public static void Prompt(AssetKind kind, string title, string folder, string suggested, string extension,
            Func<string, string, string?> create, Action<string>? created = null, Func<bool>? drawExtra = null, Func<string?>? validateExtra = null, bool select = true)
        {
            if (ProjectService.Assets is not { } assets)
                return;
            folder = AssetIndex.Normalize(folder);
            bool Taken(string name) => File.Exists(assets.FullPath(folder + "/" + name + extension)) || Directory.Exists(assets.FullPath(folder + "/" + name + extension));
            CreateDialog.Open(new CreateRequest
            {
                Title = title,
                Context = folder + "/",
                Name = CreateDialog.FreeName(suggested, Taken),
                Extension = extension,
                DrawPreview = (draw, rect) => draw.Icon(AssetIndex.IconOf(kind), rect.Center, 28.0f, AssetIndex.IconColorOf(kind)),
                Validate = name => AssetDatabase.ValidateName(name + extension) ?? (Taken(name) ? $"{name}{extension} already exists" : null) ?? validateExtra?.Invoke(),
                DrawExtra = drawExtra,
                Commit = name =>
                {
                    using IDisposable? entry = AssetUndo.Group($"{title} {name}");
                    if (create(folder, name + extension) is not string path)
                        return "It couldn't be created (see the Console)";
                    AssetUndo.Created(path);
                    Debug.Log($"[Assets] Created {path}");
                    if (select)
                    {
                        xg.editor.Selection.Set(new xg.editor.AssetRef(path));
                        ImUI.RegisteredPanels.OfType<NavigatorPanel>().FirstOrDefault()?.SelectPath(path);
                    }
                    created?.Invoke(path);
                    return null;
                },
            });
        }

        public static void Material(string folder) =>
            Prompt(AssetKind.Material, "Create Material", folder, "New Material", ".xcm", AssetTemplates.CreateMaterial, path => MaterialEditorPanel.Open(path));

        public static void Shader(string folder) =>
            Prompt(AssetKind.Shader, "Create Shader", folder, "surface.new", ".hlsl", AssetTemplates.CreateShader);

        public static void Scene(string folder) =>
            Prompt(AssetKind.Scene, "Create Scene", folder, "New Scene", xg.editor.SceneAsset.Extension, AssetTemplates.CreateScene);

        public static void Archetype(string folder) =>
            Prompt(AssetKind.Archetype, "Create Archetype", folder, "New Archetype", xg.editor.ArchetypeAsset.Extension, AssetTemplates.CreateObject,
                path => ArchetypeEditorPanel.Open(path));

        public static void Pipeline(string folder) =>
            Prompt(AssetKind.Pipeline, "Create Pipeline", folder, "New Pipeline", xg.editor.PipelineAsset.Extension, AssetTemplates.CreatePipeline,
                path => PipelineEditorPanel.Open(path));

        public static void RenderTexture(string folder) =>
            Prompt(AssetKind.RenderTexture, "Create Render Texture", folder, "New Render Texture", xg.editor.RenderTextureAsset.Extension,
                AssetTemplates.CreateRenderTexture, path => xg.editor.Selection.Set(new xg.editor.AssetRef(path)));

        public static void Mood(string folder) =>
            Prompt(AssetKind.Mood, "Create Mood", folder, "New Mood", xg.editor.MoodAsset.Extension,
                (target, file) => AssetTemplates.CreateMood(target, file), path => xg.editor.Selection.Set(new xg.editor.AssetRef(path)));

        // A mood for a field: a new one, or a copy of source. created gets its path; the selection stays.
        public static void MoodFor(string folder, string name, xg.editor.MoodAsset? source, Action<string> created) =>
            Prompt(AssetKind.Mood, source is null ? "Create Mood" : "Duplicate Mood", folder, name, xg.editor.MoodAsset.Extension,
                (target, file) => AssetTemplates.CreateMood(target, file, source), created, select: false);

        public static void DispatchGraph(string folder) =>
            Prompt(AssetKind.DispatchGraph, "Create Dispatch Graph", folder, "New Dispatch Graph", xg.editor.DispatchGraphAsset.Extension,
                (target, file) => AssetTemplates.CreateDispatchGraph(target, file), path => DispatchGraphPanel.OpenGraph(path));

        // A graph for a scene. created gets its path; the selection stays.
        public static void DispatchGraphFor(string folder, string name, Action<string> created) =>
            Prompt(AssetKind.DispatchGraph, "Create Dispatch Graph", folder, name, xg.editor.DispatchGraphAsset.Extension,
                (target, file) => AssetTemplates.CreateDispatchGraph(target, file), created, select: false);

        public static void PhysicsMaterial(string folder) =>
            Prompt(AssetKind.PhysicsMaterial, "Create Physics Material", folder, "New Physics Material", xg.editor.PhysicsMaterialAsset.Extension,
                AssetTemplates.CreatePhysicsMaterial, path => xg.editor.Selection.Set(new xg.editor.AssetRef(path)));

        public static void UIDocument(string folder) =>
            Prompt(AssetKind.UIDocument, "Create UI Document", folder, "New UI Document", xg.ui.UIFiles.DocumentExtension,
                AssetTemplates.CreateUIDocument, path => UICommands.Open(path));

        public static void UITheme(string folder) =>
            Prompt(AssetKind.UITheme, "Create UI Theme", folder, "New UI Theme", xg.ui.UIFiles.ThemeExtension,
                AssetTemplates.CreateUITheme, path => UICommands.Open(path));

        public static void ChoreoGraph(string folder) =>
            Prompt(AssetKind.ChoreoGraph, "Create Choreo Graph", folder, "New Choreo Graph", xg.editor.ChoreoGraphAsset.Extension,
                AssetTemplates.CreateChoreoGraph, path => ChoreoGraphEditorPanel.Open(path));

        // A graph that starts as data, named after what it is for.
        public static void ChoreoGraphFor(string folder, string name, ChoreoGraphData data, Action<string> created) =>
            Prompt(AssetKind.ChoreoGraph, "Create Choreo Graph", folder, name, xg.editor.ChoreoGraphAsset.Extension, (target, file) => AssetTemplates.CreateChoreoGraph(target, file, data), created);

        // Asks for the name and the [Controls] enum (preset = an enum full name to pick first), then opens the profile.
        public static void ControlProfile(string folder, string? preset = null)
        {
            IReadOnlyList<ControlEnumInfo> enums = ControlEnums.Marked;
            int index = enums.Count == 0 ? -1 : Math.Max(0, enums.ToList().FindIndex(e => e.FullName == preset || e.Name == preset));
            string[] labels = enums.Select(e => e.Type.Namespace is { Length: > 0 } ns ? $"{e.Name}  ({ns})" : e.Name).ToArray();
            const string none = "Add [Controls] to an enum to make a profile for it";
            bool DrawEnum()
            {
                if (enums.Count == 0)
                {
                    Gui.Label(none);
                    return false;
                }
                return Gui.Combo("Enum", ref index, labels);
            }
            string suggested = index >= 0 ? ControlEnums.SuggestedName(enums[index].Name) : "New Control Profile";
            Prompt(AssetKind.ControlProfile, "Create Control Profile", folder, suggested, xg.editor.ControlProfileAsset.Extension,
                (target, name) => index >= 0 ? AssetTemplates.CreateControlProfile(target, name, enums[index]) : null,
                path => xg.editor.Selection.Set(new xg.editor.AssetRef(path)), DrawEnum, () => index < 0 ? none : null);
        }

        public static void ArchetypeFromModel(string model)
        {
            int slash = model.LastIndexOf('/');
            Prompt(AssetKind.Archetype, "Create Archetype from Model", slash > 0 ? model[..slash] : AssetIndex.RootFolder, xg.editor.AssetNames.DisplayName(model),
                xg.editor.ArchetypeAsset.Extension, (folder, name) => AssetTemplates.CreateArchetypeFromModel(model, folder + "/" + name),
                path => ArchetypeEditorPanel.Open(path));
        }

        public static void Folder(string parent)
        {
            string? error = null;
            Prompt(AssetKind.Folder, "Create Folder", parent, "New Folder", string.Empty, (folder, name) =>
            {
                error = ProjectService.Assets!.CreateFolder(folder, name, out string path);
                if (error is null)
                    return path;
                Debug.LogWarning($"[Assets] {error}");
                return null;
            });
        }

        // Test hook (XG_UI_TEST_CREATE=material|shader|archetype|pipeline|rendertexture|mood|dispatchgraph|physicsmaterial|controls[=<enum>]|choreograph|scene|folder|model=<path>|group:<name>
        // |script[=<option>+<option>...][:<name>[:ok|:cancel]]): opens the prompt at frame 60, types the name at 90, logs at 120 and answers at 150
        // (no answer = stays open). Script options are [ScriptBase] labels or type names ("Component+IDrawGizmos+OnAttached").
        public static void Hook(string spec, int frame)
        {
            string[] parts = spec.Split(':');
            string folder = ImUI.RegisteredPanels.OfType<NavigatorPanel>().FirstOrDefault()?.Folder ?? AssetIndex.RootFolder;
            if (frame == 60)
            {
                switch (parts[0])
                {
                    case "material": Material(folder); break;
                    case "shader": Shader(folder); break;
                    case "archetype": Archetype(folder); break;
                    case "pipeline": Pipeline(folder); break;
                    case "rendertexture": RenderTexture(folder); break;
                    case "mood": Mood(folder); break;
                    case "dispatchgraph": DispatchGraph(folder); break;
                    case "physicsmaterial": PhysicsMaterial(folder); break;
                    case "scene": Scene(folder); break;
                    case "choreograph": ChoreoGraph(folder); break;
                    case "uidocument": UIDocument(folder); break;
                    case "uitheme": UITheme(folder); break;
                    case "folder": Folder(folder); break;
                    case var controls when controls == "controls" || controls.StartsWith("controls=", StringComparison.Ordinal):
                        ControlProfile(folder, controls.Length > "controls=".Length ? controls["controls=".Length..] : null);
                        break;
                    case "group" when SceneManager.Active is { } scene: VisibilityContextMenu.PromptGroup(scene, null); break;
                    case var model when model.StartsWith("model=", StringComparison.Ordinal): ArchetypeFromModel(model["model=".Length..]); break;
                    case var script when script == "script" || script.StartsWith("script=", StringComparison.Ordinal):
                        CreateScriptDialog.Open(folder);
                        if (script.Length > "script=".Length)
                            CreateScriptDialog.HookOptions = script["script=".Length..];
                        break;
                }
            }
            bool isScript = parts[0] == "script" || parts[0].StartsWith("script=", StringComparison.Ordinal);
            if (frame == 90 && parts.Length > 1 && parts[1].Length > 0)
            {
                if (isScript)
                    CreateScriptDialog.HookName = parts[1];
                else
                    CreateDialog.HookType(parts[1]);
            }
            else if (frame is 120 or 180)
            {
                if (isScript)
                    CreateScriptDialog.HookLog();
                else
                    CreateDialog.HookLog();
            }
            else if (frame == 150 && parts.Length > 2)
            {
                if (isScript)
                    CreateScriptDialog.HookAnswer = parts[2] == "ok";
                else
                    CreateDialog.HookAnswer(parts[2] == "ok");
            }
        }
    }
}
