// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // New assets made from the editor's Create menus.
    public static class AssetTemplates
    {
        private const string ShaderFallback =
            "// A lit surface: albedo texture times a tint.\r\n\r\n" +
            "#include \"surface.common.hlsli\"\r\n\r\n" +
            "//@group Surface\r\n" +
            "//@texture Albedo color\r\n" +
            "//@param Tint color 1,1,1,1\r\n\r\n" +
            "XGSurface EvaluateSurface(XGSurfaceInput input)\r\n{\r\n" +
            "    float4 albedo = Texture0.Sample(Sampler0, input.UV) * input.Color * Params[0];\r\n" +
            "    XGSurface surface = XGDefaultSurface(input);\r\n" +
            "    surface.Albedo = albedo.rgb;\r\n" +
            "    surface.Opacity = albedo.a;\r\n" +
            "    return surface;\r\n}\r\n";

        // A material using the project's first shader, or the built-in lit shader when the project has none. Returns its path.
        public static string? CreateMaterial(string folder, string name = "New Material.xcm")
        {
            if (ProjectService.Assets is not { } assets)
                return null;
            MaterialAsset material = new() { Meta = new System.Text.Json.Nodes.JsonObject { ["guid"] = AssetMeta.NewGuid(), ["tags"] = new System.Text.Json.Nodes.JsonArray() } };
            if (AssetBrowser.Current?.List("shader").FirstOrDefault(c => ShaderAssets.IsShaderSource(c.Path)) is { Guid.Length: > 0 } shader)
                material.Shader = shader.Guid;
            else if (EngineAssets.LitShader.Length > 0)
                material.Shader = EngineAssets.LitShader;
            return assets.CreateAsset(folder, name, material.ToJSON());
        }

        // An empty object: one root proxy named after the file. Returns its path.
        public static string? CreateObject(string folder, string name = "New Archetype.xco")
        {
            if (ProjectService.Assets is not { } assets)
                return null;
            ArchetypeAsset asset = new() { Meta = NewMeta() };
            asset.Objects.Add(new ArchetypeNodeAsset { Id = AssetMeta.NewGuid(), Name = "Root", Kind = ArchetypeNodeKind.Proxy });
            return assets.CreateAsset(folder, name, asset.ToJSON());
        }

        // An object next to an imported model: a root proxy and one Mesh Object per mesh of the model, drawing its
        // submeshes (from the model's item table). Returns its path, or null when the model has no submesh items yet.
        public static string? CreateArchetypeFromModel(string modelPath, string? path = null)
        {
            if (ProjectService.Assets is not { } assets || assets.GuidOf(modelPath) is not string modelGuid)
                return null;
            if (!AssetMetaStore.TryRead(assets.FullPath(modelPath), out AssetMeta? meta) || meta is null)
                return null;
            string name = AssetNames.DisplayName(modelPath);
            ArchetypeAsset asset = ArchetypeAsset.FromModel(name, modelGuid, meta.Items);
            Dictionary<string, AssetItem> byGuid = meta.Items.Where(i => i.Guid.Length > 0).GroupBy(i => i.Guid).ToDictionary(g => g.Key, g => g.First());
            foreach (ArchetypePartAsset part in asset.Objects.SelectMany(o => o.Parts))
                if (byGuid.TryGetValue(part.Submesh, out AssetItem? item))
                    part.Material = ModelSubmeshes.MappedMaterial(modelGuid, item);
            if (asset.Objects.Count < 2)
            {
                xg.Debug.LogWarning($"[Archetypes] {modelPath} has no submeshes yet (build it first)");
                return null;
            }
            asset.Meta = NewMeta();
            asset.Meta["names"] = new System.Text.Json.Nodes.JsonObject { [modelGuid] = modelPath };
            string folder = modelPath.Contains('/') ? modelPath[..modelPath.LastIndexOf('/')] : AssetIndex.RootFolder;
            if (path is not null)
                return assets.CreateAsset(path[..path.LastIndexOf('/')], path[(path.LastIndexOf('/') + 1)..], asset.ToJSON());
            return assets.CreateAsset(folder, name + ArchetypeAsset.Extension, asset.ToJSON());
        }

        // An empty scene. Returns its path.
        public static string? CreateScene(string folder, string name = "New Scene.xcs")
        {
            if (ProjectService.Assets is not { } assets)
                return null;
            SceneAsset scene = new() { Meta = NewMeta() };
            return assets.CreateAsset(folder, name, scene.ToJSON());
        }

        // An empty render pipeline over the base pipeline. Returns its path.
        public static string? CreatePipeline(string folder, string name = "New Pipeline.xgp")
        {
            if (ProjectService.Assets is not { } assets)
                return null;
            PipelineAsset pipeline = new() { Meta = NewMeta() };
            return assets.CreateAsset(folder, name, pipeline.ToJSON());
        }

        public static string? CreateRenderTexture(string folder, string name = "New Render Texture.xcr")
        {
            if (ProjectService.Assets is not { } assets)
                return null;
            RenderTextureAsset texture = new() { Meta = NewMeta() };
            return assets.CreateAsset(folder, name, texture.ToJSON());
        }

        // source: the mood to copy; null makes an empty one.
        public static string? CreateMood(string folder, string name = "New Mood.xcl", MoodAsset? source = null)
        {
            if (ProjectService.Assets is not { } assets)
                return null;
            MoodAsset mood = source?.Clone() ?? new MoodAsset();
            mood.Meta = NewMeta();
            return assets.CreateAsset(folder, name, mood.ToJSON());
        }

        // source: the graph to copy; null makes one with only Default.
        public static string? CreateDispatchGraph(string folder, string name = "New Dispatch Graph.xgx", DispatchGraphAsset? source = null)
        {
            if (ProjectService.Assets is not { } assets)
                return null;
            DispatchGraphAsset graph = source?.Clone() ?? new DispatchGraphAsset();
            graph.Meta = NewMeta();
            return assets.CreateAsset(folder, name, graph.ToJSON());
        }

        public static string? CreatePhysicsMaterial(string folder, string name = "New Physics Material.xcy")
        {
            if (ProjectService.Assets is not { } assets)
                return null;
            PhysicsMaterialAsset material = new() { Meta = NewMeta() };
            return assets.CreateAsset(folder, name, material.ToJSON());
        }

        // A control profile for a [Controls] enum: one entry per member, seeded from its [Bind] defaults. Returns its path.
        public static string? CreateControlProfile(string folder, string name, ControlEnumInfo controls)
        {
            if (ProjectService.Assets is not { } assets)
                return null;
            ControlProfileAsset profile = new() { Meta = NewMeta() };
            profile.Data.EnumName = controls.FullName;
            ControlProfileAsset.Sync(profile.Data, controls.Members);
            return assets.CreateAsset(folder, name, profile.ToJSON());
        }

        // A UI Document with an empty Canvas over the whole screen. Returns its path.
        public static string? CreateUIDocument(string folder, string name = "New UI Document.xui") =>
            ProjectService.Assets?.CreateAsset(folder, name, UIAssetFiles.ToText(new xg.ui.UIDocumentData { Meta = NewMeta() }.Write()));

        // A UI Theme that starts as the engine's own look. Returns its path.
        public static string? CreateUITheme(string folder, string name = "New UI Theme.xuw")
        {
            xg.ui.UIThemeData theme = xg.ui.UIThemeData.CreateDefault();
            theme.Meta = NewMeta();
            return ProjectService.Assets?.CreateAsset(folder, name, UIAssetFiles.ToText(theme.Write()));
        }

        // A Choreo Graph with one page and Start. Returns its path.
        public static string? CreateChoreoGraph(string folder, string name = "New Choreo Graph.xgg") => CreateChoreoGraph(folder, name, ChoreoGraphData.Create());

        public static string? CreateChoreoGraph(string folder, string name, ChoreoGraphData data)
        {
            if (ProjectService.Assets is not { } assets)
                return null;
            ChoreoGraphAsset graph = new() { Meta = NewMeta(), Data = data };
            return assets.CreateAsset(folder, name, graph.ToJSON());
        }

        // A Step asset with these values. Returns its path.
        public static string? CreateStep(string folder, string name, ChoreoStepData step)
        {
            if (ProjectService.Assets is not { } assets)
                return null;
            ChoreoStepAsset asset = new() { Meta = NewMeta(), Data = ChoreoStepData.FromJSON(step.ToJSON()) };
            return assets.CreateAsset(folder, name, asset.ToJSON());
        }

        private static System.Text.Json.Nodes.JsonObject NewMeta() =>
            new() { ["guid"] = AssetMeta.NewGuid(), ["tags"] = new System.Text.Json.Nodes.JsonArray() };

        // A surface shader following surface.common.hlsli, with one texture and one tint. Returns its path.
        public static string? CreateShader(string folder, string name = "surface.new.hlsl")
        {
            if (ProjectService.Assets is not { } assets)
                return null;
            return assets.CreateAsset(folder, name, ShaderFallback);
        }
    }
}
