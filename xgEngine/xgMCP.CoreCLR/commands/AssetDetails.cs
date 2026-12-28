// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.math;
using xgEditor.CoreCLR;

namespace xgMCP.CoreCLR
{
    // What asset_find says about a single asset's content, in the terms asset_edit takes.
    internal static class AssetDetails
    {
        private const int MaxObjects = 200;

        public static JsonObject Add(JsonObject result, string path)
        {
            if (EngineAssets.IsInternal(path))
                return result;
            bool builtIn = EngineAssets.IsEnginePath(path);
            if (MaterialAsset.IsMaterial(path) && !builtIn)
                Material(result, path);
            else if (ArchetypeAsset.IsArchetype(path) && !builtIn)
                Archetype(result, path);
            else if (ShaderAssets.IsShaderSource(path))
                Shader(result, path);
            else if (AssetEditCommands.IsTexture(path) && !builtIn)
                Texture(result, path);
            else if (FontAssets.IsFont(path) && !builtIn)
                Font(result, path);
            else if (AssetEditCommands.IsModel(path) && !builtIn)
                Model(result, path);
            else if (PhysicsMaterialAsset.IsPhysicsMaterial(path) && !builtIn)
                PhysicsMaterial(result, path);
            else if (ControlProfileAsset.IsControlProfile(path) && !builtIn)
                ControlProfile(result, path);
            else if (ChoreoGraphAsset.IsChoreoGraph(path) && !builtIn)
                ChoreoGraph(result, path);
            else if (UIAssetFiles.IsDocument(path) && !builtIn)
                UIDocument(result, path);
            else if (UIAssetFiles.IsTheme(path) && !builtIn)
                UITheme(result, path);
            else if (ChoreoStepAsset.IsStep(path) && !builtIn)
                Step(result, path);
            if (AssetDrafts.Unsaved(path) is not null)
                result["unsavedInEditor"] = true;
            return result;
        }

        private static void Material(JsonObject result, string path)
        {
            using MaterialDriver driver = new(path);
            if (Failed(result, driver.Error))
                return;
            JsonObject parameters = new();
            JsonObject textures = new();
            foreach (ShaderParam param in driver.Annotations?.Params ?? [])
                parameters[param.Name] = Numbers(driver.ParamValue(param).Take(param.Components));
            foreach (ShaderTexture texture in driver.Annotations?.Textures ?? [])
                textures[texture.Name] = Name(driver.TextureGuid(texture));
            result["shader"] = driver.ShaderPath;
            result["params"] = parameters;
            result["textures"] = textures;
        }

        private static void Shader(JsonObject result, string path)
        {
            ShaderAnnotations annotations = ShaderAnnotations.Parse(File.ReadAllText(ProjectService.Assets!.FullPath(path)));
            JsonArray parameters = new();
            foreach (ShaderParam param in annotations.Params)
            {
                JsonObject row = new() { ["name"] = param.Name, ["type"] = param.Type.ToString().ToLowerInvariant(), ["default"] = Numbers(param.Default.Take(param.Components)) };
                if (param.HasRange)
                    row["range"] = Numbers([param.Min!.Value, param.Max!.Value]);
                parameters.Add(row);
            }
            result["params"] = parameters;
            result["textures"] = new JsonArray(annotations.Textures.Select(t => (JsonNode)new JsonObject { ["name"] = t.Name, ["usage"] = t.Usage.ToString().ToLowerInvariant() }).ToArray());
            if (annotations.Errors.Count > 0)
                result["annotationErrors"] = new JsonArray(annotations.Errors.Select(e => (JsonNode)e).ToArray());
        }

        private static void Archetype(JsonObject result, string path)
        {
            using ArchetypeToolDriver driver = new(path);
            if (Failed(result, driver.Error))
                return;
            JsonArray objects = new();
            foreach (ArchetypeNodeAsset node in driver.Draft.Objects.Take(MaxObjects))
            {
                JsonObject row = new()
                {
                    ["id"] = node.Id,
                    ["name"] = node.Name,
                    ["kind"] = node.Kind.ToString().ToLowerInvariant(),
                    ["expose"] = node.Expose.ToString().ToLowerInvariant(),
                    ["parent"] = driver.Find(node.Parent)?.Name,
                    ["position"] = Numbers(node.Position),
                    ["rotation"] = Numbers(Euler(node)),
                    ["scale"] = Numbers(node.Scale),
                };
                if (node.Kind == ArchetypeNodeKind.Mesh)
                {
                    row["model"] = Name(node.Model);
                    JsonArray parts = new();
                    foreach (ArchetypePartAsset part in node.Parts)
                    {
                        JsonObject entry = new() { ["submesh"] = driver.SubmeshesOf(node.Model).FirstOrDefault(i => i.Guid == part.Submesh)?.Path ?? part.Submesh, ["material"] = Name(part.Material) };
                        if (part.Hidden)
                            entry["hidden"] = true;
                        parts.Add(entry);
                    }
                    row["parts"] = parts;
                }
                if (node.Components is { Count: > 0 } components)
                    row["components"] = new JsonArray(components.OfType<JsonObject>().Select(c => (JsonNode)new JsonObject { ["type"] = c["type"]?.DeepClone(), ["fields"] = Values(c["fields"] as JsonObject) }).ToArray());
                ArchetypePhysicsEdits.Describe(row, node, guid => Name(guid));
                objects.Add(row);
            }
            result["objects"] = objects;
            if (driver.Draft.Objects.Count > MaxObjects)
                result["objectCount"] = driver.Draft.Objects.Count;
            if (driver.Problems() is { Count: > 0 } problems)
                result["problems"] = new JsonArray(problems.Select(p => (JsonNode)p).ToArray());
        }

        private static void Texture(JsonObject result, string path)
        {
            using TextureImportDriver driver = new(path);
            if (Failed(result, driver.Error) || driver.Draft is not { } draft)
                return;
            JsonObject process = new();
            draft.Saved.WriteTo(process);
            result["width"] = driver.Width;
            result["height"] = driver.Height;
            result["settings"] = process["texture"]?.DeepClone();
        }

        private static void Font(JsonObject result, string path)
        {
            using FontImportDriver driver = new(path);
            if (Failed(result, driver.Error))
                return;
            result["bold"] = driver.Saved.Bold.Length > 0 ? Name(driver.Saved.Bold) : null;
            result["letters"] = AssetEditCommands.LettersName(driver.Saved.Letters);
        }

        private static void Model(JsonObject result, string path)
        {
            using ModelImportDriver driver = new(path);
            if (Failed(result, driver.Error))
                return;
            JsonArray submeshes = new();
            foreach (AssetItem item in driver.SubmeshItems.Take(MaxObjects))
                submeshes.Add(new JsonObject
                {
                    ["submesh"] = item.Path,
                    ["material"] = Name(driver.Saved.Resolve(item.Guid, ModelSubmeshes.NameOf(item), out _) ?? string.Empty),
                    ["imported"] = driver.Saved.IsMeshImported(ModelSubmeshes.MeshOf(item)),
                });
            result["settings"] = new JsonObject { ["scale"] = driver.Saved.Scale, ["upAxis"] = driver.Saved.UpAxis, ["normals"] = driver.Saved.Normals };
            result["submeshes"] = submeshes;
            result["notExtracted"] = new JsonObject { ["materials"] = driver.MaterialsToExtract, ["textures"] = driver.TexturesToExtract };
        }

        private static void PhysicsMaterial(JsonObject result, string path)
        {
            using PhysicsMaterialDriver driver = new(path);
            if (Failed(result, driver.Error))
                return;
            result["friction"] = JSONNumber.Write(driver.Saved.Friction);
            result["restitution"] = JSONNumber.Write(driver.Saved.Restitution);
            result["density"] = JSONNumber.Write(driver.Saved.Density);
            result["frictionCombine"] = PhysicsMaterialAsset.ModeName(driver.Saved.FrictionCombine);
            result["restitutionCombine"] = PhysicsMaterialAsset.ModeName(driver.Saved.RestitutionCombine);
            if (driver.Saved.Preset is { Length: > 0 } preset)
                result["acousticPreset"] = preset;
            result["transmission"] = new JsonArray(driver.Saved.Transmission.Select(t => (JsonNode?)JSONNumber.Write(t)).ToArray());
        }

        private static void ControlProfile(JsonObject result, string path)
        {
            using ControlProfileDriver driver = new(path);
            if (!Failed(result, driver.Error))
                InputCommands.AddDetails(result, driver);
        }

        private static void ChoreoGraph(JsonObject result, string path)
        {
            using ChoreoGraphDriver driver = new(path);
            if (!Failed(result, driver.Error))
                ChoreoGraphEdits.Describe(result, driver);
        }

        private static void UIDocument(JsonObject result, string path)
        {
            using UIDocumentDriver driver = new(path);
            if (!Failed(result, driver.Error))
                UIEdits.Describe(result, driver);
        }

        private static void UITheme(JsonObject result, string path)
        {
            using UIThemeDriver driver = new(path);
            if (!Failed(result, driver.Error))
                UIEdits.Describe(result, driver);
        }

        private static void Step(JsonObject result, string path)
        {
            using ChoreoStepDriver driver = new(path);
            if (!Failed(result, driver.Error))
                ChoreoGraphEdits.Describe(result, driver);
        }

        private static bool Failed(JsonObject result, string? error)
        {
            if (error is not null)
                result["error"] = error;
            return error is not null;
        }

        private static float[] Euler(ArchetypeNodeAsset node)
        {
            Vector3 euler = Transform.ToEuler(new Quaternion(node.Rotation[0], node.Rotation[1], node.Rotation[2], node.Rotation[3]));
            return [MathF.Round(euler.x, 3), MathF.Round(euler.y, 3), MathF.Round(euler.z, 3)];
        }

        private static JsonObject Values(JsonObject? fields)
        {
            JsonObject values = new();
            foreach ((string name, JsonNode? field) in fields ?? new JsonObject())
                values[name] = field is JsonObject wrapped && wrapped.ContainsKey("value") ? wrapped["value"]?.DeepClone() : field?.DeepClone();
            return values;
        }

        private static JsonNode? Name(string guid) => guid.Length == 0 ? null : ProjectService.Assets!.PathOf(guid) ?? guid + " (missing)";

        private static JsonArray Numbers(IEnumerable<float> values) => new(values.Select(v => JSONNumber.Write(MathF.Round(v, 6))).ToArray());
    }
}
