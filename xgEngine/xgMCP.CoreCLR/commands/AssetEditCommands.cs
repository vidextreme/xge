// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.math;
using xg.mcp;
using xgEditor.CoreCLR;

namespace xgMCP.CoreCLR
{
    // asset_edit: a list of operations on the project's assets. Edits of one asset go into one private driver and are
    // saved together at the end. The same code runs without saving first, which checks the call and describes it.
    internal static class AssetEditCommands
    {
        private const int MaxOperations = 200;
        private const int MaxCheckpoints = 60;

        private static readonly Dictionary<string, string[]> _operations = new(StringComparer.Ordinal)
        {
            ["folder"] = ["path"],
            ["create"] = ["path", "from", "enum"],
            ["rename"] = ["path", "name"],
            ["tags"] = ["path", "add", "remove"],
            ["build"] = ["path"],
            ["material"] = ["path", "shader", "params", "textures"],
            ["texture"] = ["path", "settings"],
            ["font"] = ["path", "bold", "letters"],
            ["model"] = ["path", "scale", "upAxis", "normals", "meshes", "materials", "extract"],
            ["object_add"] = ["path", "name", "kind", "parent", "expose", "position", "rotation", "scale", "model", "material", "materials", "submeshes", "components", .. ArchetypePhysicsEdits.Keys],
            ["object_set"] = ["path", "object", "name", "parent", "expose", "position", "rotation", "scale", "model", "material", "materials", "submeshes", "components", .. ArchetypePhysicsEdits.Keys],
            ["object_remove"] = ["path", "object"],
            ["physics_material"] = ["path", "friction", "restitution", "density", "frictionCombine", "restitutionCombine", "acousticPreset", "transmission"],
            ["controls"] = ["path", "enum", "bindings", "reset", "remove"],
            ["restore"] = ["path", "checkpoint"],
        };

        static AssetEditCommands()
        {
            foreach ((string op, string[] keys) in ChoreoGraphEdits.Operations.Concat(UIEdits.Operations))
                _operations[op] = keys;
        }

        private const string Help =
            "The operations, in order. Each is an object with op and its arguments. path is an asset (Assets/...). Assets are referenced by path or GUID, null for none. asset_find with a path shows the current values. Vectors are [x,y,z]; rotation is in degrees.\n" +
            "folder {path} creates a folder.\n" +
            "create {path, from?, enum?} the extension decides what: .xcm material, .xco archetype, .hlsl surface shader, .xpm physics material, .xcg Choreo Graph (one page with Start), .xui UI Document (an empty Canvas), .xut UI Theme (starts as the engine's own look), .xcc control profile (needs enum, the name of an enum marked [Controls]; starts with its default bindings). from copies an asset of the same type; for .xco it can also be a model, which gives one object per mesh.\n" +
            "rename {path, name} also folders; keep the extension.\n" +
            "tags {path, add?: [...], remove?: [...]}\n" +
            "build {path} builds the asset again.\n" +
            "material {path, shader?, params?: {name: number or [numbers], null for the default}, textures?: {name: image}}\n" +
            "texture {path, settings: {format: standard|uncompressed, type: color|normal|luminance, alpha: auto|none|keep, quality: normal|high, mipFilter: none|box, scale: none|half|quarter, flipGreen: bool}}\n" +
            "font {path, bold?: the .ttf for bold text, letters?: automatic|bitmap|distanceField} distance fields stay sharp at every size; automatic uses them in the scene, with an outline or a shadow, and when letters grow.\n" +
            "model {path, scale?, upAxis?: y|z, normals?: import|recalculate, meshes?: {name: imported?}, materials?: {submesh: material}, extract?: true writes the file's own materials and textures into the project}\n" +
            "object_add {path, name, kind: mesh|proxy, parent?: object, expose?: none|actor|proxy, position?, rotation?, scale?, model?, material? for every submesh, materials?: {submesh: material}, submeshes?: {submesh: drawn?}, components?: {type: {field: value}}, " + ArchetypePhysicsEdits.Help + "} adds an object to an archetype. Components need expose: actor.\n" +
            "object_set {path, object: name or id, ...as object_add} parent \"\" is the root and keeps the pose; a component of null is removed.\n" +
            "object_remove {path, object} also its children.\n" +
            "physics_material {path, friction?: 0 or more, restitution?: 0 to 1, density?: kg/m^3, frictionCombine?, restitutionCombine?: average|minimum|multiply|maximum, acousticPreset?: Generic|Brick|Concrete|Ceramic|Gravel|Carpet|Glass|Plaster|Wood|Metal|Rock, transmission?: [low, mid, high], the share of sound energy (0 to 1) that gets through}\n" +
            "controls {path, enum?, bindings?: {control: [binding, ...]}, reset?: [control, ...] to its defaults, remove?: [control, ...] that the enum no longer has} edits a control profile. A list replaces every binding of that control. A binding is a path (\"Keyboard/Space\", \"Composite/WASD\") or {path, or parts: {up, down, left, right} or {negative, positive}, name?, scheme?, interaction?, threshold?, processors?}; input_get lists the values.\n" +
            ChoreoGraphEdits.Help + "\n" +
            UIEdits.Help + "\n" +
            "restore {path, checkpoint} puts back the content or import settings a checkpoint holds.";

        public static void Register(CommandHost host)
        {
            JsonObject schema = new()
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["operations"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["description"] = Help,
                        ["items"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JsonObject
                            {
                                ["op"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(_operations.Keys.Select(k => (JsonNode)k).ToArray()) },
                                ["path"] = new JsonObject { ["type"] = "string" },
                            },
                            ["required"] = new JsonArray("op", "path"),
                        },
                    },
                },
                ["required"] = new JsonArray("operations"),
                ["additionalProperties"] = false,
            };
            host.Add(new MCPTool("asset_edit",
                "Creates and renames assets, sets tags, and edits materials, archetypes, physics materials, control profiles, Choreo Graphs, UI Documents, UI Themes and the import settings of textures and models. Changes are saved and built in the background; asset_find shows the build result and project_info how many builds wait. Assets with unsaved changes in the editor are refused. Each changed asset gets a checkpoint that restore can put back.",
                CommandKind.AssetEdit, schema, Run) { Preview = Preview });
        }

        public static bool IsTexture(string path) => AssetIndex.KindOf(Path.GetExtension(path).TrimStart('.')) == AssetKind.Image && Assets.Pipeline.CanImport(path);

        public static bool IsModel(string path) => Path.GetExtension(path).Equals(".fbx", StringComparison.OrdinalIgnoreCase);

        private static AssetDatabase Assets => ProjectService.Assets ?? throw new MCPException("No project is open.");

        // The drivers of one call. Saving is false while the call is only checked and described.
        private sealed class Batch : IDisposable
        {
            public required bool Saving;
            public readonly Dictionary<string, IAssetDriver> Drivers = new(StringComparer.OrdinalIgnoreCase);
            public readonly HashSet<string> Extract = new(StringComparer.OrdinalIgnoreCase);
            // Assets this call creates, with the GUIDs they stand for while it is only checked.
            public readonly Dictionary<string, string> Planned = new(StringComparer.OrdinalIgnoreCase);
            public readonly HashSet<string> Folders = new(StringComparer.OrdinalIgnoreCase);
            // Paths renamed in this call, old and new.
            public readonly HashSet<string> Renamed = new(StringComparer.OrdinalIgnoreCase);
            public readonly JsonObject Checkpoints = new();

            public void Dispose()
            {
                foreach (IAssetDriver driver in Drivers.Values)
                    driver.Dispose();
                Drivers.Clear();
            }
        }

        private static List<JsonObject> Operations(MCPArguments arguments)
        {
            if (arguments.Node("operations") is not JsonArray { Count: > 0 } list)
                throw new MCPException("operations must be a list with at least one operation.");
            if (list.Count > MaxOperations)
                throw new MCPException($"A call can have up to {MaxOperations} operations.");
            List<JsonObject> operations = new();
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] is not JsonObject operation || JSONRPC.Text(operation["op"]) is not string op || !_operations.TryGetValue(op, out string[]? known))
                    throw new MCPException($"Operation {i + 1}: op must be one of {string.Join(", ", _operations.Keys)}.");
                foreach ((string key, JsonNode? _) in operation)
                    if (key != "op" && !known.Contains(key))
                        throw new MCPException($"Operation {i + 1} ({op}): unknown argument {key}. Expected: {string.Join(", ", known)}.");
                operations.Add(operation);
            }
            return operations;
        }

        private static string Preview(MCPArguments arguments)
        {
            List<JsonObject> operations = Operations(arguments);
            // A running game takes changed UI Documents and Themes right away.
            if (!operations.All(o => JSONRPC.Text(o["op"])!.StartsWith("ui_", StringComparison.Ordinal)))
                SceneFileCommands.RequireEditing();
            using Batch batch = new() { Saving = false };
            StringBuilder text = new();
            text.Append("Assets, ").Append(operations.Count).AppendLine(operations.Count == 1 ? " change:" : " changes:");
            for (int i = 0; i < operations.Count; i++)
            {
                try
                {
                    text.AppendLine(Apply(operations[i], batch));
                }
                catch (MCPException e)
                {
                    throw new MCPException($"Operation {i + 1} ({JSONRPC.Text(operations[i]["op"])}): {e.Message}");
                }
            }
            foreach ((string path, IAssetDriver driver) in batch.Drivers)
                CheckProblems(path, driver);
            return text.ToString();
        }

        private static JsonNode Run(MCPArguments arguments)
        {
            Preview(arguments);
            List<JsonObject> operations = Operations(arguments);
            JsonObject result = new();
            using IDisposable? entry = AssetUndo.Group(operations.Count == 1 ? $"Edit {AssetNames.DisplayName(JSONRPC.Text(operations[0]["path"]) ?? string.Empty)}" : $"{operations.Count} Asset Edits");
            using Batch batch = new() { Saving = true };
            int done = 0;
            for (; done < operations.Count; done++)
            {
                string op = JSONRPC.Text(operations[done]["op"])!;
                try
                {
                    Apply(operations[done], batch);
                }
                catch (Exception e)
                {
                    Exception cause = e is TargetInvocationException { InnerException: { } inner } ? inner : e;
                    result["failed"] = new JsonObject { ["operation"] = done + 1, ["op"] = op, ["error"] = cause.Message };
                    if (cause is not MCPException)
                        Commands.Warn($"asset_edit, operation {done + 1}: {cause}");
                    if (JSONRPC.Text(operations[done]["path"]) is string broken && batch.Drivers.Remove(AssetIndex.Normalize(broken), out IAssetDriver? dropped))
                        dropped.Dispose();
                    break;
                }
            }
            JsonArray saved = new();
            JsonArray unsaved = new();
            foreach (string path in batch.Drivers.Keys.ToArray())
            {
                try
                {
                    Save(path, batch);
                    saved.Add(path);
                }
                catch (Exception e)
                {
                    unsaved.Add($"{path}: {e.Message}");
                }
            }
            result["done"] = done;
            result["of"] = operations.Count;
            if (saved.Count > 0)
                result["saved"] = saved;
            if (unsaved.Count > 0)
                result["notSaved"] = unsaved;
            if (batch.Checkpoints.Count > 0)
                result["checkpoints"] = batch.Checkpoints;
            JsonObject issues = new();
            foreach ((string path, IAssetDriver driver) in batch.Drivers)
                if (driver is ChoreoGraphDriver graph && ChoreoGraphEdits.Issues(graph) is { Count: > 0 } found)
                    issues[path] = new JsonArray(found.Take(50).Select(i => (JsonNode)i).ToArray());
                else if (UIEdits.Issues(driver) is { Count: > 0 } wrong)
                    issues[path] = new JsonArray(wrong.Take(50).Select(i => (JsonNode)i).ToArray());
            if (issues.Count > 0)
                result["issues"] = issues;
            result["buildsPending"] = Assets.PendingBuilds;
            return result;
        }

        // Does one operation (in the drafts only, unless the batch saves) and returns the line the user approves.
        private static string Apply(JsonObject operation, Batch batch)
        {
            string op = JSONRPC.Text(operation["op"])!;
            string path = AssetPath(SceneEditCommands.Required(operation, "path"));
            if (batch.Renamed.Contains(path))
                throw new MCPException($"{path} was renamed earlier in this call. Use another call.");
            switch (op)
            {
                case "folder":
                    return Folder(path, batch);
                case "create":
                    return Create(path, operation, batch);
                case "rename":
                    return Rename(path, operation, batch);
                case "tags":
                    return Tags(path, operation, batch);
                case "build":
                    Existing(path, batch);
                    if (!Assets.Pipeline.CanImport(path))
                        throw new MCPException($"{path} isn't built.");
                    if (batch.Saving)
                        Assets.RequestBuild(path);
                    return $"Build {path}";
                case "material":
                    return Material(Driver<MaterialDriver>(path, batch, MaterialAsset.IsMaterial, "a material", p => new MaterialDriver(p)), operation, batch);
                case "texture":
                    return Texture(Driver<TextureImportDriver>(path, batch, IsTexture, "an image", p => new TextureImportDriver(p)), operation);
                case "font":
                    return Font(FontOf(path, batch), operation, batch);
                case "model":
                    return Model(Driver<ModelImportDriver>(path, batch, IsModel, "a model file", p => new ModelImportDriver(p)), operation, batch);
                case "physics_material":
                    return PhysicsMaterial(PhysicsMaterialOf(path, batch), operation);
                case "controls":
                    return Changes($"Control profile {path}", InputCommands.Edit(Controls(path, batch), operation));
                case "restore":
                    return Restore(path, operation, batch);
                default:
                    if (UIEdits.Operations.ContainsKey(op))
                        return UIEdits.IsTheme(op) ? UIEdits.Apply(op, UITheme(path, batch), operation, (value, key) => Reference(value, batch, key))
                            : UIEdits.Apply(op, UIDocument(path, batch), operation, (value, key) => Reference(value, batch, key));
                    if (ChoreoGraphEdits.Operations.ContainsKey(op))
                        return ChoreoGraphEdits.Apply(op, ChoreoGraph(path, batch), operation, (value, key) => Reference(value, batch, key));
                    return Object(op, Archetype(path, batch), operation, batch);
            }
        }

        // ------------------------------------------------------------
        // Files
        // ------------------------------------------------------------
        private static string Folder(string path, Batch batch)
        {
            if (Exists(path) || !batch.Folders.Add(path))
                throw new MCPException($"{path} already exists.");
            CheckName(path);
            string parent = Parent(path);
            if (!Directory.Exists(Assets.FullPath(parent)) && !batch.Folders.Contains(parent))
                throw new MCPException($"there is no folder {parent}.");
            if (batch.Saving && AssetUndo.CreateFolder(parent, NameOf(path), out _) is string error)
                throw new MCPException(error);
            return $"Create the folder {path}";
        }

        private static string Create(string path, JsonObject operation, Batch batch)
        {
            if (Exists(path) || batch.Planned.ContainsKey(path))
                throw new MCPException($"{path} already exists.");
            CheckName(path);
            string parent = Parent(path);
            if (!Directory.Exists(Assets.FullPath(parent)) && !batch.Folders.Contains(parent))
                throw new MCPException($"there is no folder {parent}. Create it with folder first.");
            bool material = MaterialAsset.IsMaterial(path), archetype = ArchetypeAsset.IsArchetype(path);
            bool physics = PhysicsMaterialAsset.IsPhysicsMaterial(path), controls = ControlProfileAsset.IsControlProfile(path), graph = ChoreoGraphAsset.IsChoreoGraph(path);
            bool document = UIAssetFiles.IsDocument(path), theme = UIAssetFiles.IsTheme(path);
            if (!material && !archetype && !physics && !controls && !graph && !document && !theme && !ShaderAssets.IsShaderSource(path))
                throw new MCPException("only .xcm, .xco, .hlsl, .xpm, .xcg, .xui, .xut and .xcc assets can be created. Scenes are made with scene_file.");
            if (operation["enum"] is not null && (!controls || operation["from"] is not null))
                throw new MCPException("enum is only for a new .xcc without from.");
            ControlEnumInfo? controlEnum = controls && operation["from"] is null ? InputCommands.EnumOf(operation) : null;
            string? from = null;
            if (operation["from"] is not null)
            {
                from = Source(SceneEditCommands.Required(operation, "from"), batch);
                bool model = archetype && AssetIndex.KindOf(Path.GetExtension(from).TrimStart('.')) == AssetKind.Mesh;
                if (!model && !Path.GetExtension(from).Equals(Path.GetExtension(path), StringComparison.OrdinalIgnoreCase))
                    throw new MCPException($"{from} can't be copied to {NameOf(path)}.");
                if (!batch.Saving || !batch.Drivers.ContainsKey(from))
                    RefuseUnsaved(from);
                if (model && ModelSubmeshes.Of(Assets.GuidOf(from) ?? EngineAssets.GuidOf(from) ?? string.Empty).Count == 0)
                    throw new MCPException($"{from} has no submeshes yet. Wait until it is built.");
            }
            if (batch.Saving)
                MakeFile(path, from, controlEnum, batch);
            batch.Planned[path] = batch.Saving ? Assets.GuidOf(path) ?? string.Empty : AssetMeta.NewGuid();
            if (!batch.Saving && material)
                batch.Drivers[path] = PlannedMaterial(path, from, batch);
            if (!batch.Saving && archetype)
                batch.Drivers[path] = PlannedArchetype(path, from, batch);
            if (!batch.Saving && physics)
                batch.Drivers[path] = PlannedPhysicsMaterial(path, from, batch);
            if (!batch.Saving && controls)
                batch.Drivers[path] = PlannedControls(path, from, controlEnum, batch);
            if (!batch.Saving && graph)
                batch.Drivers[path] = PlannedGraph(path, from, batch);
            if (!batch.Saving && document)
                batch.Drivers[path] = PlannedUI(new UIDocumentDriver(path), from, batch, () => new xg.ui.UIDocumentData { Meta = PlannedMeta(path, batch) }, p => new UIDocumentDriver(p));
            if (!batch.Saving && theme)
                batch.Drivers[path] = PlannedUI(new UIThemeDriver(path), from, batch, () => PlannedTheme(path, batch), p => new UIThemeDriver(p));
            if (controlEnum is not null)
                return $"Create {path} for {controlEnum.FullName}";
            return from is null ? $"Create {path}" : $"Create {path} from {from}";
        }

        private static void MakeFile(string path, string? from, ControlEnumInfo? controls, Batch batch)
        {
            string folder = Parent(path), name = NameOf(path);
            if (from is not null && batch.Drivers.ContainsKey(from))
                Save(from, batch);
            string? made;
            if (from is null)
                made = MaterialAsset.IsMaterial(path) ? AssetTemplates.CreateMaterial(folder, name)
                    : ArchetypeAsset.IsArchetype(path) ? AssetTemplates.CreateObject(folder, name)
                    : PhysicsMaterialAsset.IsPhysicsMaterial(path) ? AssetTemplates.CreatePhysicsMaterial(folder, name)
                    : ChoreoGraphAsset.IsChoreoGraph(path) ? AssetTemplates.CreateChoreoGraph(folder, name)
                    : UIAssetFiles.IsDocument(path) ? AssetTemplates.CreateUIDocument(folder, name)
                    : UIAssetFiles.IsTheme(path) ? AssetTemplates.CreateUITheme(folder, name)
                    : controls is not null ? AssetTemplates.CreateControlProfile(folder, name, controls)
                    : AssetTemplates.CreateShader(folder, name);
            else if (MaterialAsset.IsMaterial(from))
                made = Copy(new MaterialDriver(from), d => d.SaveAs(path), path);
            else if (ArchetypeAsset.IsArchetype(from))
                made = Copy(new ArchetypeToolDriver(from), d => d.SaveAs(path), path);
            else if (ControlProfileAsset.IsControlProfile(from))
                made = Copy(new ControlProfileDriver(from), d => d.SaveAs(path), path);
            else if (ChoreoGraphAsset.IsChoreoGraph(from))
                made = Copy(new ChoreoGraphDriver(from), d => d.SaveAs(path), path);
            else if (UIAssetFiles.IsDocument(from))
                made = Copy(new UIDocumentDriver(from), d => d.SaveAs(path), path);
            else if (UIAssetFiles.IsTheme(from))
                made = Copy(new UIThemeDriver(from), d => d.SaveAs(path), path);
            else if (PhysicsMaterialAsset.IsPhysicsMaterial(from))
                made = CopyPhysicsMaterial(from, path);
            else if (ShaderAssets.IsShaderSource(from))
                made = Assets.CreateAsset(folder, name, File.ReadAllText(Assets.FullPath(from)));
            else
                made = AssetTemplates.CreateArchetypeFromModel(from, path);
            if (made != path || Assets.GuidOf(path) is null)
                throw new MCPException($"{path} couldn't be created. See console_read.");
            AssetUndo.Created(path);
            Assets.RequestBuild(path);
        }

        private static string? Copy<T>(T driver, Func<T, bool> save, string path) where T : IAssetDriver
        {
            using (driver)
                return save(driver) ? path : null;
        }

        private static string? CopyPhysicsMaterial(string from, string path)
        {
            using PhysicsMaterialDriver source = new(from);
            RequireReadable(from, source.Error);
            if (AssetTemplates.CreatePhysicsMaterial(Parent(path), NameOf(path)) is not string made)
                return null;
            using PhysicsMaterialDriver copy = new(made);
            Fill(copy, source.Saved).Apply();
            return copy.HasPendingChanges ? null : made;
        }

        private static PhysicsMaterialDriver PlannedPhysicsMaterial(string path, string? from, Batch batch)
        {
            if (from is not null && batch.Drivers.TryGetValue(from, out IAssetDriver? open) && open is PhysicsMaterialDriver edited)
                return Fill(new PhysicsMaterialDriver(path), edited.Draft);
            if (from is null)
                return Fill(new PhysicsMaterialDriver(path), new PhysicsMaterialAsset());
            using PhysicsMaterialDriver source = new(from);
            RequireReadable(from, source.Error);
            return Fill(new PhysicsMaterialDriver(path), source.Draft);
        }

        private static PhysicsMaterialDriver Fill(PhysicsMaterialDriver driver, PhysicsMaterialAsset content)
        {
            driver.Draft.Friction = content.Friction;
            driver.Draft.Restitution = content.Restitution;
            driver.Draft.Density = content.Density;
            driver.Draft.FrictionCombine = content.FrictionCombine;
            driver.Draft.RestitutionCombine = content.RestitutionCombine;
            driver.Draft.CopyAcoustics(content);
            return driver;
        }

        private static ChoreoGraphDriver PlannedGraph(string path, string? from, Batch batch)
        {
            ChoreoGraphDriver driver = new(path);
            if (from is null)
            {
                ChoreoGraphEdits.Fill(driver, ChoreoGraphData.Create());
            }
            else if (batch.Drivers.TryGetValue(from, out IAssetDriver? open) && open is ChoreoGraphDriver edited)
            {
                ChoreoGraphEdits.Fill(driver, edited.Graph);
            }
            else
            {
                using ChoreoGraphDriver source = new(from);
                RequireReadable(from, source.Error);
                ChoreoGraphEdits.Fill(driver, source.Graph);
            }
            return driver;
        }

        private static JsonObject PlannedMeta(string path, Batch batch) => new() { ["guid"] = batch.Planned[path] };

        private static xg.ui.UIThemeData PlannedTheme(string path, Batch batch)
        {
            xg.ui.UIThemeData theme = xg.ui.UIThemeData.CreateDefault();
            theme.Meta = PlannedMeta(path, batch);
            return theme;
        }

        private static UIAssetDriver<T> PlannedUI<T>(UIAssetDriver<T> driver, string? from, Batch batch, Func<T> create, Func<string, UIAssetDriver<T>> open) where T : class
        {
            if (from is null)
            {
                driver.Fill(create());
            }
            else if (batch.Drivers.TryGetValue(from, out IAssetDriver? edited) && edited is UIAssetDriver<T> other)
            {
                driver.Fill(create());
                driver.Restore(other.Content);
            }
            else
            {
                using UIAssetDriver<T> source = open(from);
                RequireReadable(from, source.Error);
                driver.Fill(create());
                driver.Restore(source.Content);
            }
            return driver;
        }

        private static ControlProfileDriver PlannedControls(string path, string? from, ControlEnumInfo? controls, Batch batch)
        {
            if (from is not null && batch.Drivers.TryGetValue(from, out IAssetDriver? open) && open is ControlProfileDriver edited)
                return Fill(new ControlProfileDriver(path), edited.Draft.Data);
            if (from is null)
                return Fill(new ControlProfileDriver(path), new ControlProfileData { EnumName = controls!.FullName });
            using ControlProfileDriver source = new(from);
            RequireReadable(from, source.Error);
            return Fill(new ControlProfileDriver(path), source.Draft.Data);
        }

        private static ControlProfileDriver Fill(ControlProfileDriver driver, ControlProfileData content)
        {
            driver.Draft.Data = content.Clone();
            if (ControlEnums.Find(content.EnumName) is { } controls)
                driver.ChangeEnum(controls);
            driver.Changed();
            return driver;
        }

        private static MaterialDriver PlannedMaterial(string path, string? from, Batch batch)
        {
            if (from is not null && batch.Drivers.TryGetValue(from, out IAssetDriver? open) && open is MaterialDriver edited)
                return Fill(new MaterialDriver(path), edited.Draft);
            if (from is null)
                return Fill(new MaterialDriver(path), new MaterialAsset { Shader = AssetBrowser.Current?.List("shader").FirstOrDefault(c => ShaderAssets.IsShaderSource(c.Path)).Guid is { Length: > 0 } first ? first : EngineAssets.LitShader });
            using MaterialDriver source = new(from);
            RequireReadable(from, source.Error);
            return Fill(new MaterialDriver(path), source.Draft);
        }

        private static MaterialDriver Fill(MaterialDriver driver, MaterialAsset content)
        {
            driver.Draft.Params.Clear();
            driver.Draft.Textures.Clear();
            foreach ((string name, float[] value) in content.Params)
                driver.Draft.Params[name] = (float[])value.Clone();
            foreach ((string name, string value) in content.Textures)
                driver.Draft.Textures[name] = value;
            driver.SetShader(content.Shader);
            return driver;
        }

        private static ArchetypeToolDriver PlannedArchetype(string path, string? from, Batch batch)
        {
            ArchetypeToolDriver driver = new(path);
            if (from is null)
                driver.Draft.Objects.Add(new ArchetypeNodeAsset { Id = AssetMeta.NewGuid(), Name = "Root", Kind = ArchetypeNodeKind.Proxy });
            else if (batch.Drivers.TryGetValue(from, out IAssetDriver? open) && open is ArchetypeToolDriver edited)
                Fill(driver, edited.Draft);
            else if (ArchetypeAsset.IsArchetype(from))
            {
                using ArchetypeToolDriver source = new(from);
                RequireReadable(from, source.Error);
                Fill(driver, source.Draft);
            }
            else
            {
                string guid = Assets.GuidOf(from) ?? EngineAssets.GuidOf(from)!;
                Fill(driver, ArchetypeAsset.FromModel(AssetNames.DisplayName(from), guid, ModelSubmeshes.Of(guid)));
            }
            return driver;
        }

        private static void Fill(ArchetypeToolDriver driver, ArchetypeAsset content)
        {
            driver.Draft.Objects.Clear();
            driver.Draft.Objects.AddRange(content.Clone().Objects);
            driver.Changed();
        }

        private static string Rename(string path, JsonObject operation, Batch batch)
        {
            string name = SceneEditCommands.Name(operation);
            AssetEntry entry = Assets.Index.Find(path) ?? throw new MCPException($"there is no asset {path}.");
            if (path == AssetIndex.RootFolder)
                throw new MCPException("Assets can't be renamed.");
            if (AssetDatabase.ValidateName(name) is string invalid)
                throw new MCPException(invalid + ".");
            if (!entry.IsFolder && !Path.GetExtension(name).Equals(Path.GetExtension(path), StringComparison.OrdinalIgnoreCase))
                throw new MCPException($"the name must keep the extension {Path.GetExtension(path)}.");
            string target = Parent(path) + "/" + name;
            if (!string.Equals(path, target, StringComparison.OrdinalIgnoreCase) && (Exists(target) || batch.Planned.ContainsKey(target)))
                throw new MCPException($"{target} already exists.");
            if (batch.Drivers.Keys.Concat(batch.Planned.Keys).Concat(batch.Folders).Any(p => Under(p, path)))
                throw new MCPException($"{path} is changed earlier in this call. Rename it in another call.");
            RefuseUnsaved(path);
            if (SceneManager.Scenes.FirstOrDefault(s => s.Path is { } scene && Under(scene, path)) is { } open)
                throw new MCPException($"the scene {open.Path} is open. Open another one first.");
            if (batch.Saving && AssetUndo.Rename(path, name) is string error)
                throw new MCPException(error + ".");
            batch.Renamed.Add(path);
            batch.Renamed.Add(target);
            return $"Rename {path} to {SceneEditCommands.Quote(name)}";
        }

        private static string Tags(string path, JsonObject operation, Batch batch)
        {
            Existing(path, batch);
            List<string> add = TagList(operation, "add"), remove = TagList(operation, "remove");
            if (add.Count + remove.Count == 0)
                throw new MCPException("add or remove is missing.");
            if (batch.Saving)
            {
                if (!Assets.Tags!.Set(path, Assets.TagsOf(path).Except(remove).Union(add)))
                    throw new MCPException("the tags couldn't be saved. See console_read.");
            }
            string[] parts = [add.Count > 0 ? "add " + string.Join(", ", add) : "", remove.Count > 0 ? "remove " + string.Join(", ", remove) : ""];
            return $"Tags of {path}: {string.Join("; ", parts.Where(p => p.Length > 0))}";
        }

        private static List<string> TagList(JsonObject operation, string key)
        {
            List<string> tags = new();
            if (operation[key] is null)
                return tags;
            foreach (JsonNode? node in operation[key] as JsonArray ?? throw SceneEditCommands.Wrong(key, "a list of tags"))
            {
                string text = SceneEditCommands.Plain(JSONRPC.Text(node) ?? throw SceneEditCommands.Wrong(key, "a list of tags"), key);
                string tag = AssetTags.NormalizeTag(text);
                if (tag.Length == 0 || tag.StartsWith('@'))
                    throw new MCPException($"{SceneEditCommands.Quote(text)} isn't a tag that can be set.");
                tags.Add(tag);
            }
            return tags;
        }

        // ------------------------------------------------------------
        // Materials, textures, models
        // ------------------------------------------------------------
        private static string Material(MaterialDriver driver, JsonObject operation, Batch batch)
        {
            List<string> changes = new();
            if (operation.ContainsKey("shader"))
            {
                (string path, string guid) = Reference(operation["shader"], batch, "shader");
                if (!ShaderAssets.IsShaderSource(path))
                    throw new MCPException($"{path} isn't a shader.");
                driver.SetShader(guid);
                changes.Add("shader " + path);
            }
            driver.RefreshAnnotations();
            bool unknown = driver.Annotations is null && !batch.Saving && batch.Planned.ContainsValue(driver.Draft.Shader);
            if (driver.Annotations is null && !unknown && (operation["params"] is not null || operation["textures"] is not null))
                throw new MCPException("its shader can't be read, so its values aren't known. Set shader.");
            foreach ((string name, JsonNode? value) in Map(operation, "params"))
            {
                SceneEditCommands.Plain(name, "a param name");
                ShaderParam? param = driver.Annotations?.FindParam(name);
                if (param is null && !unknown)
                    throw new MCPException($"the shader has no param {name}. Params: {string.Join(", ", driver.Annotations!.Params.Select(p => p.Name))}.");
                if (value is null)
                {
                    driver.Draft.Params.Remove(name);
                    driver.Changed();
                    changes.Add($"{name} = default");
                    continue;
                }
                float[] values = value is JsonArray list ? list.Select(n => (float)SceneEditCommands.Finite(n, name)).ToArray() : [(float)SceneEditCommands.Finite(value, name)];
                if (param is not null && values.Length != param.Components)
                    throw SceneEditCommands.Wrong(name, param.Components == 1 ? "a number" : $"{param.Components} numbers");
                if (values.Length is 0 or > 4)
                    throw SceneEditCommands.Wrong(name, "1 to 4 numbers");
                float[] full = param is null ? new float[4] : driver.ParamValue(param);
                values.CopyTo(full, 0);
                driver.SetParam(name, full);
                changes.Add($"{name} = {value.ToJsonString(JSONRPC.Compact)}");
            }
            foreach ((string name, JsonNode? value) in Map(operation, "textures"))
            {
                SceneEditCommands.Plain(name, "a texture name");
                if (driver.Annotations?.FindTexture(name) is null && !unknown)
                    throw new MCPException($"the shader has no texture {name}. Textures: {string.Join(", ", driver.Annotations!.Textures.Select(t => t.Name))}.");
                (string path, string guid) = Reference(value, batch, name);
                if (guid.Length > 0 && AssetIndex.KindOf(Path.GetExtension(path).TrimStart('.')) != AssetKind.Image && !RenderTextureAsset.IsRenderTexture(path))
                    throw new MCPException($"{path} isn't an image or a render texture.");
                driver.SetTexture(name, guid);
                changes.Add($"{name} = {(guid.Length > 0 ? path : "none")}");
            }
            return Changes($"Material {driver.Path}", changes);
        }

        private static PhysicsMaterialDriver PhysicsMaterialOf(string path, Batch batch) =>
            Driver<PhysicsMaterialDriver>(path, batch, PhysicsMaterialAsset.IsPhysicsMaterial, "a physics material", p => new PhysicsMaterialDriver(p));

        private static ControlProfileDriver Controls(string path, Batch batch) =>
            Driver<ControlProfileDriver>(path, batch, ControlProfileAsset.IsControlProfile, "a control profile", p => new ControlProfileDriver(p));

        private static UIDocumentDriver UIDocument(string path, Batch batch) =>
            Driver<UIDocumentDriver>(path, batch, UIAssetFiles.IsDocument, "a UI Document", p => new UIDocumentDriver(p));

        private static UIThemeDriver UITheme(string path, Batch batch) =>
            Driver<UIThemeDriver>(path, batch, UIAssetFiles.IsTheme, "a UI Theme", p => new UIThemeDriver(p));

        private static ChoreoGraphDriver ChoreoGraph(string path, Batch batch) =>
            Driver<ChoreoGraphDriver>(path, batch, ChoreoGraphAsset.IsChoreoGraph, "a Choreo Graph", p => new ChoreoGraphDriver(p));

        private static string PhysicsMaterial(PhysicsMaterialDriver driver, JsonObject operation)
        {
            List<string> changes = new();
            PhysicsMaterialAsset draft = driver.Draft;
            if (operation["friction"] is JsonNode friction)
            {
                changes.Add($"friction = {friction.ToJsonString()} (was {JSONNumber.Write(draft.Friction)})");
                draft.Friction = (float)SceneEditCommands.Finite(friction, "friction");
            }
            if (operation["restitution"] is JsonNode restitution)
            {
                changes.Add($"restitution = {restitution.ToJsonString()} (was {JSONNumber.Write(draft.Restitution)})");
                draft.Restitution = (float)SceneEditCommands.Finite(restitution, "restitution");
            }
            if (operation["density"] is JsonNode density)
            {
                changes.Add($"density = {density.ToJsonString()} (was {JSONNumber.Write(draft.Density)})");
                draft.Density = (float)SceneEditCommands.Finite(density, "density");
            }
            if (operation["frictionCombine"] is not null)
            {
                draft.FrictionCombine = Combine(operation, "frictionCombine");
                changes.Add("frictionCombine = " + PhysicsMaterialAsset.ModeName(draft.FrictionCombine));
            }
            if (operation["restitutionCombine"] is not null)
            {
                draft.RestitutionCombine = Combine(operation, "restitutionCombine");
                changes.Add("restitutionCombine = " + PhysicsMaterialAsset.ModeName(draft.RestitutionCombine));
            }
            if (operation["acousticPreset"] is not null)
            {
                draft.Preset = Choice(operation, "acousticPreset", AcousticPreset.All.Select(p => p.Name).ToArray());
                changes.Add("acousticPreset = " + draft.Preset);
            }
            if (operation["transmission"] is JsonNode transmission)
            {
                if (transmission is not JsonArray { Count: 3 } bands || bands.Any(b => b is null))
                    throw new MCPException("transmission is three numbers: low, mid, high.");
                for (int band = 0; band < 3; band++)
                    draft.Transmission[band] = (float)SceneEditCommands.Finite(bands[band]!, "transmission");
                changes.Add("transmission = " + transmission.ToJsonString());
            }
            return draft.Problem() is string problem ? throw new MCPException(problem + ".") : Changes($"Physics material {driver.Path}", changes);
        }

        private static PhysicsCombineMode Combine(JsonObject operation, string key)
        {
            string mode = Choice(operation, key, Enum.GetValues<PhysicsCombineMode>().Select(PhysicsMaterialAsset.ModeName).ToArray());
            return Enum.GetValues<PhysicsCombineMode>().First(m => PhysicsMaterialAsset.ModeName(m) == mode);
        }

        private static string Texture(TextureImportDriver driver, JsonObject operation)
        {
            List<string> changes = new();
            TextureSettings settings = driver.Draft!.Draft;
            foreach ((string key, JsonNode? value) in Map(operation, "settings"))
            {
                string[]? choices = key switch
                {
                    "format" => Enum.GetNames<TextureCompression>(),
                    "type" => Enum.GetNames<TextureUsage>(),
                    "alpha" => Enum.GetNames<TextureAlpha>(),
                    "quality" => Enum.GetNames<TextureQuality>(),
                    "mipFilter" => Enum.GetNames<TextureMipFilter>(),
                    "scale" => Enum.GetNames<TextureScale>(),
                    "flipGreen" => null,
                    _ => throw new MCPException($"there is no setting {SceneEditCommands.Plain(key, "a setting")}. Settings: format, type, alpha, quality, mipFilter, scale, flipGreen."),
                };
                string text;
                if (choices is null)
                    text = Flag(value, key) ? "true" : "false";
                else
                    text = choices.FirstOrDefault(c => c.Equals(JSONRPC.Text(value), StringComparison.OrdinalIgnoreCase))?.ToLowerInvariant()
                        ?? throw SceneEditCommands.Wrong(key, string.Join(", ", choices).ToLowerInvariant());
                settings = settings.WithText($"{key}={text}");
                changes.Add($"{key} = {text}");
            }
            driver.Draft.Draft = settings;
            return Changes($"Texture {driver.Path}", changes);
        }

        private static FontImportDriver FontOf(string path, Batch batch) => Driver<FontImportDriver>(path, batch, FontAssets.IsFont, "a font", p => new FontImportDriver(p));

        private static string Font(FontImportDriver driver, JsonObject operation, Batch batch)
        {
            List<string> changes = new();
            if (operation.ContainsKey("bold"))
            {
                (string path, string guid) = Reference(operation["bold"], batch, "bold");
                driver.Draft = driver.Draft with { Bold = guid };
                changes.Add($"bold = {(guid.Length > 0 ? path : "none")}");
            }
            if (operation.ContainsKey("letters"))
            {
                string[] names = Enum.GetValues<FontLetters>().Select(LettersName).ToArray();
                driver.Draft = driver.Draft with { Letters = (FontLetters)Array.IndexOf(names, Choice(operation, "letters", names)) };
                changes.Add($"letters = {LettersName(driver.Draft.Letters)}");
            }
            return driver.Problem(driver.Draft) is { } problem ? throw new MCPException(problem + ".") : Changes($"Font {driver.Path}", changes);
        }

        internal static string LettersName(FontLetters letters) => System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(letters.ToString());

        private static string Model(ModelImportDriver driver, JsonObject operation, Batch batch)
        {
            List<string> changes = new();
            if (operation["scale"] is JsonNode scale)
            {
                double value = SceneEditCommands.Finite(scale, "scale");
                if (value is < 0.0001 or > 100000.0)
                    throw SceneEditCommands.Wrong("scale", "between 0.0001 and 100000");
                driver.Draft.Scale = (float)value;
                changes.Add($"scale = {scale.ToJsonString()}");
            }
            if (operation["upAxis"] is not null)
            {
                driver.Draft.UpAxis = Choice(operation, "upAxis", "y", "z");
                changes.Add("up axis = " + driver.Draft.UpAxis);
            }
            if (operation["normals"] is not null)
            {
                driver.Draft.Normals = Choice(operation, "normals", "import", "recalculate");
                changes.Add("normals = " + driver.Draft.Normals);
            }
            foreach ((string mesh, JsonNode? value) in Map(operation, "meshes"))
            {
                if (!driver.MeshNames.Contains(mesh))
                    throw new MCPException($"there is no mesh {SceneEditCommands.Plain(mesh, "a mesh")}. Meshes: {string.Join(", ", driver.MeshNames.Take(50))}.");
                driver.SetMeshImported(mesh, Flag(value, mesh));
                changes.Add($"mesh {SceneEditCommands.Plain(mesh, "a mesh")} {(Flag(value, mesh) ? "imported" : "not imported")}");
            }
            foreach ((string submesh, JsonNode? value) in Map(operation, "materials"))
            {
                AssetItem item = Submesh(driver.SubmeshItems.ToList(), submesh);
                (string path, string guid) = MaterialReference(value, batch, submesh);
                driver.SetMaterial(item.Guid, guid.Length > 0 ? guid : null);
                changes.Add($"{SceneEditCommands.Plain(item.Path, "a submesh")} = {(guid.Length > 0 ? path : "its own material")}");
            }
            driver.Changed();
            if (operation["extract"] is JsonNode extract && Flag(extract, "extract"))
            {
                if (driver.ExtractCount == 0)
                    throw new MCPException("there is nothing left to extract.");
                batch.Extract.Add(driver.Path);
                changes.Add($"extract {driver.MaterialsToExtract} material(s) to {driver.DefaultMaterialFolder} and {driver.TexturesToExtract} texture(s) to {driver.DefaultTextureFolder}");
            }
            return Changes($"Model {driver.Path}", changes);
        }

        // ------------------------------------------------------------
        // Archetypes
        // ------------------------------------------------------------
        private static ArchetypeToolDriver Archetype(string path, Batch batch) =>
            Driver<ArchetypeToolDriver>(path, batch, ArchetypeAsset.IsArchetype, "an archetype", p => new ArchetypeToolDriver(p));

        private static string Object(string op, ArchetypeToolDriver driver, JsonObject operation, Batch batch)
        {
            if (op == "object_remove")
            {
                ArchetypeNodeAsset doomed = Node(driver, operation, "object");
                int children = driver.Draft.Objects.Count(o => driver.IsDescendant(o.Id, doomed.Id));
                driver.Remove(doomed.Id);
                return $"{driver.Path}: remove {Quoted(doomed)}{(children > 0 ? $" and the {children} object(s) under it" : string.Empty)}";
            }
            if (op == "object_add")
            {
                string name = SceneEditCommands.Name(operation);
                ArchetypeNodeKind kind = Choice(operation, "kind", "mesh", "proxy") == "mesh" ? ArchetypeNodeKind.Mesh : ArchetypeNodeKind.Proxy;
                string parent = SceneEditCommands.IsEmpty(operation["parent"]) ? string.Empty : Node(driver, operation, "parent").Id;
                RequireFree(driver, name, null);
                ArchetypeNodeAsset added = driver.Add(kind, parent);
                added.Name = name;
                return Changes($"{driver.Path}: add {kind.ToString().ToLowerInvariant()} {Quoted(added)}{(parent.Length > 0 ? " under " + Quoted(driver.Find(parent)!) : string.Empty)}",
                    Set(driver, added, operation, batch), true);
            }
            ArchetypeNodeAsset node = Node(driver, operation, "object");
            string title = $"{driver.Path}: {Quoted(node)}";
            List<string> changes = new();
            if (operation["name"] is not null)
            {
                string name = SceneEditCommands.Name(operation);
                RequireFree(driver, name, node);
                node.Name = name;
                changes.Add("rename to " + SceneEditCommands.Quote(name));
            }
            if (operation.ContainsKey("parent"))
            {
                ArchetypeNodeAsset? parent = SceneEditCommands.IsEmpty(operation["parent"]) ? null : Node(driver, operation, "parent");
                if (node.Parent != (parent?.Id ?? string.Empty) && !driver.SetParent(node.Id, parent?.Id ?? string.Empty))
                    throw new MCPException("an object can't be moved under itself or its children.");
                changes.Add(parent is null ? "move to the root" : "move under " + Quoted(parent));
            }
            changes.AddRange(Set(driver, node, operation, batch));
            return Changes(title, changes);
        }

        private static List<string> Set(ArchetypeToolDriver driver, ArchetypeNodeAsset node, JsonObject operation, Batch batch)
        {
            List<string> changes = new();
            if (operation["expose"] is not null)
            {
                string expose = Choice(operation, "expose", "none", "actor", "proxy");
                node.Expose = Enum.Parse<ArchetypeNodeExpose>(expose, true);
                changes.Add("expose = " + expose);
            }
            if (operation["position"] is JsonNode position)
            {
                Vector3 v = SceneEditCommands.Vector(position, "position");
                node.Position = [v.x, v.y, v.z];
                changes.Add("position " + SceneEditCommands.Show(v));
            }
            if (operation["rotation"] is JsonNode rotation)
            {
                Vector3 v = SceneEditCommands.Vector(rotation, "rotation");
                Quaternion q = Transform.FromEuler(v);
                node.Rotation = [q.x, q.y, q.z, q.w];
                changes.Add("rotation " + SceneEditCommands.Show(v));
            }
            if (operation["scale"] is JsonNode scale)
            {
                Vector3 v = SceneEditCommands.Vector(scale, "scale");
                node.Scale = [v.x, v.y, v.z];
                changes.Add("scale " + SceneEditCommands.Show(v));
            }
            bool draws = operation.ContainsKey("model") || operation["material"] is not null || operation["materials"] is not null || operation["submeshes"] is not null;
            if (draws && node.Kind != ArchetypeNodeKind.Mesh)
                throw new MCPException("a proxy draws nothing. Use kind mesh.");
            if (operation.ContainsKey("model"))
            {
                (string path, string guid) = Reference(operation["model"], batch, "model");
                if (guid.Length > 0 && AssetIndex.KindOf(Path.GetExtension(path).TrimStart('.')) != AssetKind.Mesh)
                    throw new MCPException($"{path} isn't a model.");
                if (guid.Length > 0 && driver.SubmeshesOf(guid).Count == 0)
                    throw new MCPException($"{path} has no submeshes yet. Wait until it is built.");
                driver.SetModel(node, guid);
                changes.Add("model = " + (guid.Length > 0 ? path : "none"));
            }
            if (operation.ContainsKey("material"))
            {
                (string path, string guid) = MaterialReference(operation["material"], batch, "material");
                foreach (AssetItem item in driver.SubmeshesOf(node.Model))
                    driver.SetPartMaterial(node, item.Guid, guid);
                changes.Add("material = " + (guid.Length > 0 ? path : "default"));
            }
            foreach ((string submesh, JsonNode? value) in Map(operation, "materials"))
            {
                AssetItem item = Submesh(driver.SubmeshesOf(node.Model), submesh);
                (string path, string guid) = MaterialReference(value, batch, submesh);
                driver.SetPartMaterial(node, item.Guid, guid);
                changes.Add($"{SceneEditCommands.Plain(item.Path, "a submesh")} = {(guid.Length > 0 ? path : "default")}");
            }
            foreach ((string submesh, JsonNode? value) in Map(operation, "submeshes"))
            {
                AssetItem item = Submesh(driver.SubmeshesOf(node.Model), submesh);
                driver.SetPartIncluded(node, item.Guid, Flag(value, submesh));
                changes.Add($"{SceneEditCommands.Plain(item.Path, "a submesh")} {(Flag(value, submesh) ? "drawn" : "hidden")}");
            }
            foreach ((string type, JsonNode? value) in Map(operation, "components"))
                changes.Add(Component(node, type, value));
            changes.AddRange(ArchetypePhysicsEdits.Set(node, operation, (value, key) => Reference(value, batch, key)));
            driver.Changed();
            return changes;
        }

        private static string Component(ArchetypeNodeAsset node, string name, JsonNode? value)
        {
            if (node.Expose != ArchetypeNodeExpose.Actor && value is not null)
                throw new MCPException("only objects exposed as an actor can have components.");
            ComponentType type = SceneEditCommands.TypeOf(new JsonObject { ["component"] = name });
            if (type.Type == typeof(Transform))
                throw new MCPException("use position, rotation and scale for the Transform.");
            JsonObject? entry = node.Components?.OfType<JsonObject>().FirstOrDefault(c => JSONRPC.Text(c["type"]) == type.Key);
            if (value is null)
            {
                if (entry is null || !node.Components!.Remove(entry))
                    throw new MCPException($"the object has no {type.Name}.");
                return "remove " + type.Name;
            }
            JsonObject fields = value as JsonObject ?? throw SceneEditCommands.Wrong(name, "an object with field values, or null");
            if (fields.Count > 0 && TypeBridge.Derives(type.Type, typeof(ComponentDataSet)))
                throw new MCPException($"the component data of {type.Name} can't be authored in an archetype.");
            object instance = Activator.CreateInstance(type.Type)!;
            if (entry?["fields"] is JsonObject stored)
                ReloadState.ApplyFields(instance, stored);
            SceneEditCommands.SetFields(instance, fields);
            JsonObject captured = ReloadState.CaptureFields(instance);
            if (entry is null)
                (node.Components ??= new JsonArray()).Add((JsonNode)new JsonObject { ["id"] = SceneAsset.NewComponentId(), ["type"] = type.Key, ["fields"] = captured });
            else
                entry["fields"] = captured;
            return $"{(entry is null ? "add" : "set")} {type.Name} {fields.ToJsonString(JSONRPC.Compact)}";
        }

        private static ArchetypeNodeAsset Node(ArchetypeToolDriver driver, JsonObject operation, string key)
        {
            string text = SceneEditCommands.Required(operation, key);
            if (driver.Find(text) is { } byId)
                return byId;
            List<ArchetypeNodeAsset> named = driver.Draft.Objects.Where(o => o.Name == text).ToList();
            return named.Count switch
            {
                1 => named[0],
                0 => throw new MCPException($"there is no object {SceneEditCommands.Plain(text, key)}. Objects: {string.Join(", ", driver.Draft.Objects.Take(50).Select(o => o.Name))}."),
                _ => throw new MCPException($"{named.Count} objects are named {text}. Use the id from asset_find."),
            };
        }

        private static string Quoted(ArchetypeNodeAsset node) => SceneEditCommands.Quote(node.Name);

        private static void RequireFree(ArchetypeToolDriver driver, string name, ArchetypeNodeAsset? except)
        {
            if (driver.Draft.Objects.Any(o => o != except && o.Name == name))
                throw new MCPException($"an object is already named {name}.");
        }

        // ------------------------------------------------------------
        // Saving and checkpoints
        // ------------------------------------------------------------
        private static T Driver<T>(string path, Batch batch, Func<string, bool> matches, string what, Func<string, T> create) where T : class, IAssetDriver
        {
            if (!matches(path))
                throw new MCPException($"{path} isn't {what}.");
            if (batch.Drivers.TryGetValue(path, out IAssetDriver? open))
                return (T)open;
            Existing(path, batch);
            RefuseUnsaved(path);
            T driver = create(path);
            string? error = driver switch
            {
                MaterialDriver material => material.Error,
                ArchetypeToolDriver archetype => archetype.Error,
                TextureImportDriver texture => texture.Error ?? (texture.Draft is null ? "It can't be read." : null),
                ModelImportDriver model => model.Error,
                FontImportDriver font => font.Error,
                PhysicsMaterialDriver physics => physics.Error,
                ControlProfileDriver controls => controls.Error,
                ChoreoGraphDriver graph => graph.Error,
                UIDocumentDriver document => document.Error,
                UIThemeDriver theme => theme.Error,
                _ => null,
            };
            if (error is not null)
            {
                driver.Dispose();
                throw new MCPException($"{path} can't be edited: {error}");
            }
            batch.Drivers[path] = driver;
            return driver;
        }

        private static void CheckProblems(string path, IAssetDriver driver)
        {
            if (driver is ArchetypeToolDriver archetype && archetype.Problems() is { Count: > 0 } problems)
                throw new MCPException($"{path} wouldn't build: {string.Join("; ", problems)}");
        }

        private static void Save(string path, Batch batch)
        {
            IAssetDriver driver = batch.Drivers[path];
            RefuseUnsaved(path, driver);
            CheckProblems(path, driver);
            bool extract = batch.Extract.Remove(path);
            if (!driver.HasPendingChanges && !extract)
                return;
            batch.Checkpoints[path] = Checkpoint(path);
            AssetUndo.Overwrite($"Edit {AssetNames.DisplayName(path)}", path, () =>
            {
                if (driver is ModelImportDriver model)
                {
                    if (extract)
                        model.Extract();
                    model.SaveSettings();
                }
                else
                {
                    driver.Apply();
                }
                return true;
            });
            if (driver.HasPendingChanges)
                throw new MCPException("it couldn't be saved. See console_read.");
        }

        private static string Stored(string path) => AssetMetaStore.IsEmbedded(path) ? Assets.FullPath(path) : Assets.FullPath(path) + AssetMeta.Extension;

        private static string CheckpointFolder => Path.Combine(ProjectService.Current!.Root, "UserSettings", "MCP.checkpoints", "assets");

        private static string Checkpoint(string path)
        {
            string directory = Directory.CreateDirectory(CheckpointFolder).FullName;
            string stem = new(AssetNames.DisplayName(path).Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
            string name = $"{DateTime.Now:yyyyMMdd-HHmmss-fff}-{stem}";
            for (int i = 1; File.Exists(Path.Combine(directory, name)); i++)
                name = $"{DateTime.Now:yyyyMMdd-HHmmss-fff}-{stem}-{i}";
            File.Copy(Stored(path), Path.Combine(directory, name));
            foreach (string old in Directory.GetFiles(directory).OrderDescending(StringComparer.Ordinal).Skip(MaxCheckpoints))
                File.Delete(old);
            return name;
        }

        private static string Restore(string path, JsonObject operation, Batch batch)
        {
            string name = SceneEditCommands.Required(operation, "checkpoint");
            string file = Path.Combine(CheckpointFolder, name);
            if (!name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') || !File.Exists(file))
                throw new MCPException("there is no such checkpoint.");
            Existing(path, batch);
            JsonObject content = JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? throw new MCPException("the checkpoint can't be read.");
            string? guid = JSONRPC.Text(AssetMetaStore.IsEmbedded(path) ? content[AssetMetaStore.EmbeddedKey]?["guid"] : content["guid"]);
            if (guid is null || !string.Equals(guid, Assets.GuidOf(path), StringComparison.OrdinalIgnoreCase))
                throw new MCPException($"that checkpoint is of another asset than {path}.");
            if (MaterialAsset.IsMaterial(path))
                Fill(Driver<MaterialDriver>(path, batch, MaterialAsset.IsMaterial, "a material", p => new MaterialDriver(p)), MaterialAsset.Parse(content.ToJsonString()));
            else if (ArchetypeAsset.IsArchetype(path))
                Fill(Archetype(path, batch), ArchetypeAsset.Parse(content.ToJsonString()));
            else if (PhysicsMaterialAsset.IsPhysicsMaterial(path))
                Fill(PhysicsMaterialOf(path, batch), PhysicsMaterialAsset.Parse(content.ToJsonString()));
            else if (ControlProfileAsset.IsControlProfile(path))
                Fill(Controls(path, batch), ControlProfileAsset.Parse(content.ToJsonString()).Data);
            else if (ChoreoGraphAsset.IsChoreoGraph(path))
                ChoreoGraphEdits.Fill(ChoreoGraph(path, batch), ChoreoGraphAsset.Parse(content.ToJsonString()).Data);
            else if (UIAssetFiles.IsDocument(path))
                UIDocument(path, batch).Restore(xg.ui.UIDocumentData.Parse(content.ToJsonString()).Write(false).ToJsonString());
            else if (UIAssetFiles.IsTheme(path))
                UITheme(path, batch).Restore(xg.ui.UIThemeData.Parse(content.ToJsonString()).Write(false).ToJsonString());
            else if (IsTexture(path))
                Driver<TextureImportDriver>(path, batch, IsTexture, "an image", p => new TextureImportDriver(p)).Draft!.Draft = TextureSettings.From(content["importer"]?["process"] as JsonObject ?? new JsonObject());
            else if (FontAssets.IsFont(path))
                FontOf(path, batch).Draft = FontSettings.From(content["importer"]?["process"] as JsonObject ?? new JsonObject());
            else if (IsModel(path))
                Driver<ModelImportDriver>(path, batch, IsModel, "a model file", p => new ModelImportDriver(p)).SetDraft(ModelImportSettings.FromJSON(content["importer"]?["import"] as JsonObject));
            else
                throw new MCPException($"{path} has no content a checkpoint can restore.");
            return $"Restore {path} from checkpoint {name}";
        }

        private static void RefuseUnsaved(string path, IAssetDriver? own = null)
        {
            if (own is not null ? AssetDrafts.UnsavedElsewhere(path, own) : AssetDrafts.Unsaved(path) is not null)
                throw new MCPException($"{path} has unsaved changes in the editor. Save or revert them there first.");
        }

        private static void RequireReadable(string path, string? error)
        {
            if (error is not null)
                throw new MCPException($"{path} can't be read: {error}");
        }

        // ------------------------------------------------------------
        // Paths and values
        // ------------------------------------------------------------
        private static string AssetPath(string text)
        {
            string path = ProjectCommands.Checked(SceneEditCommands.Plain(text, "path"));
            if (EngineAssets.IsEnginePath(path))
                throw new MCPException($"{path} is a built-in asset and can't be changed. Copy it with create and from.");
            return Assets.Index.Find(path)?.RelPath ?? AssetIndex.RootFolder + path[AssetIndex.RootFolder.Length..];
        }

        private static bool Under(string path, string folder) =>
            path.Equals(folder, StringComparison.OrdinalIgnoreCase) || path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase);

        private static string Parent(string path) => path.LastIndexOf('/') is > 0 and int slash ? path[..slash] : AssetIndex.RootFolder;

        private static string NameOf(string path) => path[(path.LastIndexOf('/') + 1)..];

        private static bool Exists(string path) => File.Exists(Assets.FullPath(path)) || Directory.Exists(Assets.FullPath(path));

        private static void CheckName(string path)
        {
            if (AssetDatabase.ValidateName(NameOf(path)) is string error)
                throw new MCPException(error + ".");
        }

        private static void Existing(string path, Batch batch)
        {
            if (batch.Planned.ContainsKey(path))
                return;
            if (Assets.Index.Find(path) is not { IsFolder: false } || Assets.GuidOf(path) is null)
                throw new MCPException($"there is no asset {path}.");
        }

        // A source to copy: a project asset, a built-in one, or one created earlier in this call.
        private static string Source(string text, Batch batch)
        {
            string normalized = AssetIndex.Normalize(text);
            return batch.Planned.ContainsKey(normalized) ? normalized : SceneEditCommands.AssetGuid(text).Path;
        }

        private static (string Path, string Guid) Reference(JsonNode? node, Batch batch, string key)
        {
            if (SceneEditCommands.IsEmpty(node))
                return (string.Empty, string.Empty);
            string text = JSONRPC.Text(node) ?? throw SceneEditCommands.Wrong(key, "an asset path, a GUID or null");
            if (batch.Planned.TryGetValue(AssetIndex.Normalize(text), out string? planned))
                return (AssetIndex.Normalize(text), planned);
            (string path, string guid) = SceneEditCommands.AssetGuid(text);
            return batch.Renamed.Contains(path) ? throw new MCPException($"{path} was renamed earlier in this call. Use another call.") : (path, guid);
        }

        private static (string Path, string Guid) MaterialReference(JsonNode? node, Batch batch, string key)
        {
            (string path, string guid) = Reference(node, batch, key);
            return guid.Length == 0 || MaterialAsset.IsMaterial(path) ? (path, guid) : throw new MCPException($"{path} isn't a material.");
        }

        private static AssetItem Submesh(IReadOnlyList<AssetItem> items, string text) =>
            items.FirstOrDefault(i => i.Guid == text || i.Path == text)
            ?? throw new MCPException($"there is no submesh {SceneEditCommands.Plain(text, "a submesh")}. Submeshes: {string.Join(", ", items.Take(50).Select(i => i.Path))}.");

        private static JsonObject Map(JsonObject operation, string key) => operation[key] switch
        {
            null => new JsonObject(),
            JsonObject map => map,
            _ => throw SceneEditCommands.Wrong(key, "an object"),
        };

        private static bool Flag(JsonNode? node, string key) =>
            node is JsonValue value && value.TryGetValue(out bool flag) ? flag : throw SceneEditCommands.Wrong(SceneEditCommands.Plain(key, "a name"), "true or false");

        private static string Choice(JsonObject operation, string key, params string[] choices)
        {
            string text = SceneEditCommands.Required(operation, key);
            return choices.Contains(text) ? text : throw SceneEditCommands.Wrong(key, string.Join(", ", choices));
        }

        private static string Changes(string title, List<string> changes, bool optional = false)
        {
            if (changes.Count == 0 && !optional)
                throw new MCPException("nothing to change.");
            return changes.Count == 0 ? title : title + ": " + string.Join(", ", changes);
        }
    }
}
