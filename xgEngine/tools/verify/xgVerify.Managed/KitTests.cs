// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.editor;

internal static partial class Program
{
    private static void TestKitModel()
    {
        KitAssembly xam = KitAssembly.Parse("{ \"name\": \"Weather.Editor\", \"version\": \"1.2.0\", \"description\": \"Rain\", \"platform\": \"editor\", \"includeFolder\": \"Editor\", \"references\": [\"Weather\"], \"future\": 3 }");
        Check(xam.IsEditor && xam.AutoReferenced && xam.EmbedAssets && xam.References.Count == 1, ".xam defaults");
        Check(xam.Version == "1.2.0" && xam.Description == "Rain", ".xam reads the DLL version and description");
        string written = KitJSON.Serialize(xam);
        Check(written.Contains("\"future\": 3") && written.Contains("\"platform\": \"editor\"") && written.EndsWith("\r\n"), "unknown keys survive and enums write as names");
        Check(!written.Contains("\"kit\"") && !written.Contains("\"mount\""), ".xam has no kit fields");

        KitAssembly second = KitRules.DefaultAssembly("Weather", KitPlatform.Runtime);
        second.Version = "1.2.0";
        KitInfo info = KitInfo.From("Weather", new[] { ("Runtime/Weather.Runtime.xam", second), ("Editor/Weather.Editor.xam", xam) });
        Check(info.Name == "Weather" && info.Version == "1.2.0" && info.Platform == KitPlatform.Both && info.Description == "Rain"
            && info.Assemblies[0] == "Editor/Weather.Editor.xam", "kit info: folder name, shared version, both platforms");
        second.Version = "2.0.0";
        Check(KitInfo.From("Weather", new[] { ("a.xam", second), ("b.xam", xam) }).Version.Length == 0, "kit info: no version when the .xam files differ");
        Check(KitRules.IsVersion("1.0.0") && !KitRules.IsVersion("1.0") && !KitRules.IsVersion("1.0.0-beta"), "DLL versions are major.minor.patch");
        KitAssembly clone = xam.Clone();
        clone.Name = "Other";
        Check(xam.Name == "Weather.Editor", "Clone is a copy");

        KitRegistry registry = KitRegistry.Parse("{ \"version\": 1, \"kits\": [ { \"id\": \"Weather\", \"type\": \"folder\", \"source\": \"Kits/Weather\", \"copies\": { \"Rain.xcm\": { \"target\": \"Assets/Kits/Weather/Rain.xcm\", \"hash\": \"ab\" } } } ] }");
        Check(registry.Kits.Count == 1 && registry.Find("weather")?.Type == KitType.Folder, "registry entries, found ignoring case");
        Check(registry.Find("Weather")!.Copies.ContainsKey("rain.XCM"), "copies are keyed ignoring case");
        Check(KitRegistry.Parse(KitJSON.Serialize(registry)).Kits[0].Copies["Rain.xcm"].Target == "Assets/Kits/Weather/Rain.xcm", "registry round trip");

        Check(!KitJSON.Serialize(registry).Contains("inPlace"), "a project's entries stay as they were");

        KitSwitches switches = KitSwitches.Parse("{ \"version\": 1, \"off\": [\"A.Tools\"], \"future\": 1 }");
        Check(switches.IsOff("a.tools") && !switches.IsOff("B"), "kits switched off here, found ignoring case");
        switches.Set("A.TOOLS", true);
        switches.Set("B", false);
        switches.Set("b", false);
        Check(switches.Off.SequenceEqual(new[] { "b" }) && KitJSON.Serialize(switches).Contains("\"future\": 1"), "switches: on removes, off adds once, unknown keys stay");

        string editorFolder = Path.Combine(Path.GetTempPath(), "xge", "bin");
        string inEditor = Path.Combine(editorFolder, "Tools.dll");
        string beside = Path.Combine(Path.GetTempPath(), "xge", "binary", "Tools.dll");
        Check(KitSource.Store(inEditor, editorFolder) == "$(EditorFolder)/Tools.dll" && KitSource.Store(inEditor, editorFolder + Path.DirectorySeparatorChar) == "$(EditorFolder)/Tools.dll", "a DLL of the editor is stored relative to it");
        Check(KitSource.Resolve("$(EditorFolder)/Tools.dll", Path.Combine(Path.GetTempPath(), "other")) == Path.Combine(Path.GetTempPath(), "other", "Tools.dll"), "and found in the editor that runs");
        Check(!KitSource.Store(beside, editorFolder).Contains('$') && KitSource.Resolve(KitSource.Store(beside, editorFolder), editorFolder) == beside, "other files keep their full path");

        Check(KitRules.ValidateUserKit(new[] { KitPlatform.Editor }) is null && KitRules.ValidateUserKit(new[] { KitPlatform.Editor, KitPlatform.Runtime }) is not null, "user kits are editor only");
        Check(KitRules.DefaultParent(KitPlatform.Runtime, new[] { "xgEditor.CoreCLR" }) == "game.kernel" && KitRules.DefaultParent(KitPlatform.Editor, new[] { "xgEditorKit.Managed" }) == "editor.kernel"
            && KitRules.DefaultParent(KitPlatform.Editor, new[] { "xgEditorKit.Managed", "xgEditor.CoreCLR" }) == "editor", "a module that uses the editor starts under it");

        Check(KitRules.ValidateKitName("Weather") is null && KitRules.ValidateKitName("xg.Kits.Weather_2") is null, "valid kit names");
        Check(KitRules.ValidateKitName("") is not null && KitRules.ValidateKitName("2Fast") is not null && KitRules.ValidateKitName("My Kit") is not null
            && KitRules.ValidateKitName("Weather-FX") is not null && KitRules.ValidateKitName("xg..Kits") is not null && KitRules.ValidateKitName("xg.") is not null, "invalid kit names");
        Check(KitRules.ValidateVersion("1.0.0") is null && KitRules.ValidateVersion("2.1-beta") is null && KitRules.ValidateVersion("one") is not null, "versions");
        Check(KitRules.ValidateIncludeFolder("Runtime/Scripts") is null && KitRules.ValidateIncludeFolder("../x") is not null && KitRules.ValidateIncludeFolder(" ") is null, "folders (empty = the kit root)");
        Check(KitRules.CompareVersions("1.10", "1.9") > 0 && KitRules.CompareVersions("1.0", "1.0.0") == 0 && KitRules.CompareVersions("0.9", "1.0") < 0, "version order");

        KitAssembly runtime = KitRules.DefaultAssembly("Weather", KitPlatform.Runtime);
        KitAssembly editor = KitRules.DefaultAssembly("Weather", KitPlatform.Editor);
        Check(runtime.Name == "Weather.Runtime" && runtime.IncludeFolder == "Runtime" && runtime.AutoReferenced && runtime.References.SequenceEqual(new[] { "xgSharedKit.Managed" })
            && editor.Name == "Weather.Editor" && editor.IncludeFolder == "Editor" && !editor.AutoReferenced && editor.References.SequenceEqual(new[] { "xgEditorKit.Managed" })
            && editor.Defines.SequenceEqual(new[] { "XG_EDITOR" }), "default assemblies follow the kit name");
        Check(KitRules.DefaultAssembly("xg.Kits.Terrain", KitPlatform.Editor).Name == "xg.Kits.Terrain.Editor", "dotted kit names");
        Check(KitRules.ValidateAssemblies(new[] { runtime, editor }).Count == 0, "the default pair is valid");
        Check(KitRules.ValidateAssemblies(Array.Empty<KitAssembly>()).Count == 1, "at least one assembly");
        KitAssembly bad = runtime.Clone();
        bad.References.Add("xgEditorKit.Managed");
        Check(KitRules.ValidateAssemblies(new[] { bad }).Any(e => e.Contains("can't reference")), "runtime can't reference the editor SDK");
        KitAssembly bad2 = runtime.Clone();
        bad2.References.Add(editor.Name);
        Check(KitRules.ValidateAssemblies(new[] { bad2, editor }).Any(e => e.Contains("can't reference")), "runtime can't reference the kit's editor assembly");
        KitAssembly same = editor.Clone();
        same.IncludeFolder = "runtime/";
        Check(KitRules.ValidateAssemblies(new[] { runtime, same }).Any(e => e.Contains("same folder")), "distinct folders");
        KitAssembly rootA = runtime.Clone();
        KitAssembly rootB = editor.Clone();
        rootA.IncludeFolder = rootB.IncludeFolder = "";
        Check(KitRules.ValidateAssemblies(new[] { rootA, rootB }).Any(e => e.Contains("kit root")), "two .xam files at the kit root");
        string stored = KitJSON.Serialize(runtime);
        Check(!stored.Contains("includeFolder") && !stored.Contains("rootNamespace"), ".xam stores neither include folder nor root namespace");
        KitAssembly old = KitAssembly.Parse("{ \"name\": \"Old\", \"rootNamespace\": \"Old.Ns\", \"includeFolder\": \"Runtime\" }");
        Check(old.IncludeFolder.Length == 0 && KitJSON.Serialize(old).Contains("\"rootNamespace\": \"Old.Ns\""), "old .xam keys survive untouched");
        KitAssembly twin = runtime.Clone();
        twin.IncludeFolder = "Other";
        Check(KitRules.ValidateAssemblies(new[] { runtime, twin }).Any(e => e.Contains("Two assemblies")), "distinct names");
        Check(KitRules.PlatformOf(new[] { runtime, editor }) == KitPlatform.Both && KitRules.PlatformOf(new[] { editor }) == KitPlatform.Editor
            && KitRules.PlatformOf(new[] { runtime }) == KitPlatform.Runtime, "kit platform from its assemblies");
        Check(KitRules.ToIdentifier("Weather-FX") == "WeatherFX" && KitRules.ToIdentifier("3d") == "_3d", "identifiers");
    }

    private static void TestKitBuild()
    {
        Dictionary<string, IReadOnlyList<string>> references = new()
        {
            ["Weather.Editor"] = new[] { "Weather", "xgEditorKit.Managed" },
            ["Weather"] = new[] { "Core" },
            ["Core"] = Array.Empty<string>(),
        };
        List<string>? order = KitProjects.Order(references, out _);
        Check(order is not null && order.IndexOf("Core") < order.IndexOf("Weather") && order.IndexOf("Weather") < order.IndexOf("Weather.Editor"), "references build first");
        Dictionary<string, IReadOnlyList<string>> loop = new() { ["A"] = new[] { "B" }, ["B"] = new[] { "C" }, ["C"] = new[] { "a" } };
        Check(KitProjects.Order(loop, out List<string> cycle) is null && cycle.Count >= 3, "a reference loop is reported");

        KitAssembly editor = KitRules.DefaultAssembly("Weather", KitPlatform.Editor);
        string csproj = KitProjects.Csproj(new KitProjectSpec
        {
            Assembly = editor,
            SourceFolder = "C:/Game/Kits/Weather/Editor",
            ExcludedFolders = new[] { "C:/Game/Kits/Weather/Editor/Gizmos" },
            OutputPath = "C:/Game/Library/Build/Editor",
            IntermediatePath = "C:/Game/Library/obj/Kits/Weather.Editor",
            SdkDirectory = "C:/xge/sdk/",
            ProjectReferences = new[] { "C:/Game/Library/Kits/Projects/Weather.csproj" },
            AssetManifestPath = "C:/Game/Library/Kits/Projects/Weather.Editor.kit-assets.json",
        });
        Check(csproj.IndexOf("BaseIntermediateOutputPath") < csproj.IndexOf("Sdk.props") && csproj.TrimEnd().EndsWith("</Project>"), "intermediate path before the SDK props");
        Check(csproj.Contains("<AssemblyName>Weather.Editor</AssemblyName>") && csproj.Contains("XGE_EDITOR"), "editor csproj name and define");
        Check(csproj.Contains("C:\\Game\\Kits\\Weather\\Editor\\**\\*.cs") && csproj.Contains("C:\\Game\\Kits\\Weather\\Editor\\Gizmos\\**"), "sources and nested .xam folders excluded");
        Check(csproj.Contains("xgEditorKit.Managed.dll") && csproj.Contains("<Private>false</Private>") && !csproj.Contains("xgEditor.CoreCLR.dll"), "editor SDK references");
        Check(!System.Text.RegularExpressions.Regex.IsMatch(csproj, "Include=\"[^\"]*\\.xam\"") && csproj.Contains("LogicalName=\"kit-assets.json\"") && csproj.Contains("kitasset/%(RecursiveDir)"), "the asset list and assets are embedded, not the .xam");
        Check(csproj.Contains("<Version>0.1.0</Version>") && !csproj.Contains("RootNamespace"), "the .xam version becomes the assembly version; no root namespace");
        Check(csproj.Contains("Weather.csproj\" Private=\"false\""), "kit project references");
        KitAssembly runtime = KitRules.DefaultAssembly("Weather", KitPlatform.Runtime);
        runtime.EmbedAssets = false;
        string plain = KitProjects.Csproj(new KitProjectSpec { Assembly = runtime, SourceFolder = "C:/K/Runtime", OutputPath = "C:/O", IntermediatePath = "C:/I", SdkDirectory = "C:/S" });
        Check(!plain.Contains("xgEditorKit") && !plain.Contains("kitasset/") && !plain.Contains("XGE_EDITOR"), "runtime csproj without assets");
        string items = KitProjects.ProjectItems(new[] { ("C:/P/Weather.csproj", true), ("C:/P/Hidden.csproj", false) }, new[] { "C:/Game/Library/Kits/Fx/Fx.dll" });
        Check(items.Contains("<ProjectReference Include=\"C:/P/Weather.csproj\" Private=\"false\" />") && items.Contains("<Reference Include=\"Fx\">")
            && items.Contains("Hidden.csproj\" ReferenceOutputAssembly=\"false\"") && !items.Contains("<Private>true"), "project items stay in Library/Kits");
        Check(KitProjects.ProjectItems(Array.Empty<(string, bool)>(), Array.Empty<string>()).Length == 0, "no kits, no items");
        Check(KitProjects.ProjectItems(Array.Empty<(string, bool)>(), new[] { "C:/K/A.dll" }, "'$(X)' == 'a'").Contains("<ItemGroup Label=\"Kits\" Condition=\"&apos;$(X)&apos; == &apos;a&apos;\">"), "kit items can have a condition");
        string player = KitProjects.PlayerItems(new[] { "/Kits/Weather.dll" });
        Check(player.Contains("<HintPath>/Kits/Weather.dll</HintPath>") && !player.Contains("Private") && player.Contains("<TrimmerRootAssembly Include=\"Weather\" />")
            && KitProjects.PlayerItems(Array.Empty<string>()).Length == 0, "a built game compiles each kit in and keeps it whole");
    }

    private static void TestKitAssets()
    {
        string a = KitGuids.Derive("Weather", "Materials/Rain.xcm");
        Check(a.Length == 32 && AssetMeta.IsValidGuid(a), "derived GUIDs are valid");
        Check(a == KitGuids.Derive("weather", "Materials\\Rain.xcm") && a == KitGuids.Derive("Weather", "/materials/rain.xcm"), "stable across case and separators");
        Check(a != KitGuids.Derive("Weather", "Materials/Snow.xcm") && a != KitGuids.Derive("Storm", "Materials/Rain.xcm"), "distinct for other paths and kits");
        Check(a[12] == '5', "version 5 nibble");

        KitAssetManifest manifest = new() { Kit = "Weather", Version = "1.0.0", Assembly = "Weather", Platform = KitPlatform.Runtime };
        manifest.Files.Add(new KitAssetFile { Path = "Materials/Rain.xcm", Guid = a, Hash = "00" });
        KitAssetManifest back = KitAssetManifest.Parse(manifest.ToJSON());
        Check(back.Files.Count == 1 && back.Files[0].Guid == a && back.Platform == KitPlatform.Runtime, "asset manifest round trip");

        Check(KitCopies.Evaluate("h1", "h1", "h1") == KitCopyStatus.Unchanged, "unchanged copy");
        Check(KitCopies.Evaluate("h1", "h2", "h1") == KitCopyStatus.Edited, "edited copy");
        Check(KitCopies.Evaluate("h1", "h1", "h3") == KitCopyStatus.KitChanged, "kit updated");
        Check(KitCopies.Evaluate("h1", "h2", "h3") == KitCopyStatus.BothChanged, "both changed");
        Check(KitCopies.Evaluate("h1", null, "h1") == KitCopyStatus.Missing, "deleted copy");
        Check(KitCopies.TargetOf("Weather", null, "Materials/Rain.xcm") == "Assets/Kits/Weather/Materials/Rain.xcm", "default copy target");
        Check(KitCopies.TargetOf("Weather", "Assets/Sky/", "Rain.xcm") == "Assets/Sky/Rain.xcm" && KitCopies.TargetOf("Weather", "Sky", "Rain.xcm") == "Assets/Sky/Rain.xcm", "mounted copy target");

        var files = new List<(string, string, string, string)>
        {
            ("Weather", "Rain.xcm", "g1", "Assets/Kits/Weather/Rain.xcm"),
            ("Weather", "Snow.xcm", "g2", "Assets/Kits/Weather/Snow.xcm"),
            ("Storm", "Bolt.xcm", "g1", "Assets/Kits/Storm/Bolt.xcm"),
            ("Storm", "Cloud.xcm", "g9", "Assets/Kits/Storm/Cloud.xcm"),
            ("Fog", "Mist.xcm", "g3", "Assets/Kits/Fog/Mist.xcm"),
            ("Fog", "Haze.xcm", "g4", "Assets/Kits/Fog/Haze.xcm"),
        };
        List<KitConflict> conflicts = KitConflicts.Find(files,
            guid => guid == "g3" ? "Assets/Mist.xcm" : null,
            path => path == "Assets/Kits/Fog/Haze.xcm" || path == "Assets/Kits/Weather/Snow.xcm",
            (kit, path) => kit == "Weather" && path == "Snow.xcm");
        Check(conflicts.Any(c => c.Kind == KitConflictKind.GuidInKits && c.Kit == "Storm"), "the second kit with a GUID loses");
        Check(!conflicts.Any(c => c.Path == "Cloud.xcm"), "a blocked kit reports only its first clash");
        Check(conflicts.Any(c => c.Kind == KitConflictKind.GuidInAssets && c.Path == "Mist.xcm"), "Assets wins a GUID clash");
        Check(conflicts.Any(c => c.Kind == KitConflictKind.PathTaken && c.Path == "Haze.xcm"), "a taken copy target");
        Check(!conflicts.Any(c => c.Path == "Snow.xcm"), "the kit's own copy isn't a conflict");
        Check(KitConflicts.Blocked(conflicts).SetEquals(new[] { "Storm" }), "blocked kits");

        Check(KitDetect.PlatformFromReferences(new[] { "System.Runtime", "xgSharedKit.Managed" }) == KitPlatform.Runtime, "runtime from references");
        Check(KitDetect.PlatformFromReferences(new[] { "xgSharedKit.Managed", "xgEditorKit.Managed" }) == KitPlatform.Editor, "editor from references");
        Check(KitDetect.PlatformFromReferences(new[] { "System.Runtime" }) is null, "unknown platform");
        string self = typeof(System.Text.Json.JsonSerializer).Assembly.Location;
        if (self.Length > 0 && File.Exists(self))
        {
            KitDllInfo info = KitDetect.Inspect(self);
            Check(info.Managed && info.Error is null && info.References.Count > 0, "inspects a managed DLL without loading it");
        }
        string? kernel32 = Environment.OSVersion.Platform == PlatformID.Win32NT ? Path.Combine(Environment.SystemDirectory, "kernel32.dll") : null;
        if (kernel32 is not null && File.Exists(kernel32))
        {
            KitDllInfo native = KitDetect.Inspect(kernel32);
            Check(!native.Managed && native.Exports.Contains("GetProcAddress") && !native.ScriptModule, "reads a native DLL's exports");
        }
    }
}
