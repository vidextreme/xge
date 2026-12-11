// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;

namespace xg.editor
{
    // What an imported DLL is, read from its file without loading it.
    public sealed class KitDllInfo
    {
        public required string Path { get; init; }
        public bool Managed { get; init; }
        public string AssemblyName { get; init; } = string.Empty;
        public string AssemblyVersion { get; init; } = string.Empty;
        public IReadOnlyList<string> References { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> Exports { get; init; } = Array.Empty<string>();
        // Managed: the assembly's name, version and description. Native: the .xam next to the DLL, if any.
        public KitInfo? Manifest { get; init; }
        public KitAssetManifest? Assets { get; init; }
        public IReadOnlyList<string> Resources { get; init; } = Array.Empty<string>();
        // A native XG_CreateScriptModule export, or a managed <Assembly>.ScriptEntry type.
        public bool ScriptModule { get; init; }
        public KitPlatform Platform { get; init; }
        // How the platform was found: "manifest", "references" or "ask".
        public string PlatformSource { get; init; } = "ask";
        public string? Warning { get; init; }
        public string? Error { get; init; }
    }

    public static class KitDetect
    {
        public const string NativeScriptModuleExport = "XG_CreateScriptModule";

        // Editor when it references an editor-only SDK assembly, Runtime when it references the shared kit; null = unknown.
        public static KitPlatform? PlatformFromReferences(IEnumerable<string> references)
        {
            bool shared = false;
            foreach (string reference in references)
            {
                if (KitRules.IsEditorSdkReference(reference))
                    return KitPlatform.Editor;
                shared |= string.Equals(reference, "xgSharedKit.Managed", StringComparison.OrdinalIgnoreCase);
            }
            return shared ? KitPlatform.Runtime : null;
        }

        // Detection order: an embedded (or sidecar) manifest, then the references, then the caller asks.
        public static KitDllInfo Inspect(string path)
        {
            try
            {
                using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using PEReader pe = new(stream);
                if (!pe.PEHeaders.IsDll)
                    return new KitDllInfo { Path = path, Error = "Not a DLL" };
                return pe.HasMetadata ? InspectManaged(path, pe) : InspectNative(path, pe);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidOperationException)
            {
                return new KitDllInfo { Path = path, Error = e.Message };
            }
        }

        private static KitDllInfo InspectManaged(string path, PEReader pe)
        {
            MetadataReader md = pe.GetMetadataReader();
            AssemblyDefinition assembly = md.GetAssemblyDefinition();
            string name = md.GetString(assembly.Name);
            List<string> references = md.AssemblyReferences.Select(h => md.GetString(md.GetAssemblyReference(h).Name)).ToList();
            List<string> resources = new();
            KitAssetManifest? assets = null;
            string description = string.Empty;
            foreach (CustomAttributeHandle handle in assembly.GetCustomAttributes())
            {
                CustomAttribute attribute = md.GetCustomAttribute(handle);
                if (AttributeName(md, attribute) == "AssemblyDescriptionAttribute" && FirstStringArgument(md, attribute) is string text)
                    description = text;
            }
            foreach (ManifestResourceHandle handle in md.ManifestResources)
            {
                ManifestResource resource = md.GetManifestResource(handle);
                string resourceName = md.GetString(resource.Name);
                resources.Add(resourceName);
                if (resourceName == KitProjects.AssetManifestResource && ReadResource(pe, resource) is byte[] list)
                    assets = KitAssetManifest.Parse(Encoding.UTF8.GetString(list));
            }
            bool scriptModule = md.TypeDefinitions.Select(md.GetTypeDefinition)
                .Any(t => md.GetString(t.Name) == "ScriptEntry" && md.GetString(t.Namespace) == name);

            KitPlatform? fromReferences = PlatformFromReferences(references);
            KitPlatform? declared = assets?.Platform;
            KitPlatform platform = declared ?? fromReferences ?? KitPlatform.Runtime;
            string source = declared is not null ? "manifest" : fromReferences is not null ? "references" : "ask";
            string? warning = null;
            if (declared == KitPlatform.Runtime && fromReferences == KitPlatform.Editor)
                warning = $"{name} says it is a runtime assembly but references the editor API; it can't run in a player";
            return new KitDllInfo
            {
                Path = path,
                Managed = true,
                AssemblyName = name,
                AssemblyVersion = assembly.Version.ToString(),
                References = references,
                Resources = resources,
                Manifest = new KitInfo
                {
                    Name = name,
                    Version = $"{assembly.Version.Major}.{assembly.Version.Minor}.{System.Math.Max(assembly.Version.Build, 0)}",
                    Description = description,
                    Platform = platform,
                },
                Assets = assets,
                ScriptModule = scriptModule,
                Platform = platform,
                PlatformSource = source,
                Warning = warning,
            };
        }

        private static string? AttributeName(MetadataReader md, CustomAttribute attribute)
        {
            if (attribute.Constructor.Kind == HandleKind.MemberReference)
            {
                MemberReference ctor = md.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
                if (ctor.Parent.Kind == HandleKind.TypeReference)
                    return md.GetString(md.GetTypeReference((TypeReferenceHandle)ctor.Parent).Name);
            }
            else if (attribute.Constructor.Kind == HandleKind.MethodDefinition)
            {
                MethodDefinition ctor = md.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor);
                return md.GetString(md.GetTypeDefinition(ctor.GetDeclaringType()).Name);
            }
            return null;
        }

        private static string? FirstStringArgument(MetadataReader md, CustomAttribute attribute)
        {
            BlobReader blob = md.GetBlobReader(attribute.Value);
            if (blob.Length < 3 || blob.ReadUInt16() != 1)
                return null;
            return blob.ReadSerializedString();
        }

        // The embedded resources whose names start with prefix (prefix removed), read without loading the assembly.
        public static List<(string Name, byte[] Data)> ReadResources(string path, string prefix)
        {
            List<(string, byte[])> found = new();
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using PEReader pe = new(stream);
            if (!pe.HasMetadata)
                return found;
            MetadataReader md = pe.GetMetadataReader();
            foreach (ManifestResourceHandle handle in md.ManifestResources)
            {
                ManifestResource resource = md.GetManifestResource(handle);
                string name = md.GetString(resource.Name);
                if (name.StartsWith(prefix, StringComparison.Ordinal) && ReadResource(pe, resource) is byte[] data)
                    found.Add((name[prefix.Length..], data));
            }
            return found;
        }

        private static byte[]? ReadResource(PEReader pe, ManifestResource resource)
        {
            if (!resource.Implementation.IsNil || pe.PEHeaders.CorHeader is not { } cor)
                return null;
            PEMemoryBlock block = pe.GetSectionData(cor.ResourcesDirectory.RelativeVirtualAddress);
            BlobReader reader = block.GetReader();
            reader.Offset = (int)resource.Offset;
            int length = reader.ReadInt32();
            return reader.ReadBytes(length);
        }

        // The .xam next to a native DLL kit that describes it ("Weather.dll" -> "Weather.xam").
        public static string SidecarOf(string dllPath) => System.IO.Path.ChangeExtension(dllPath, KitAssembly.Extension);

        private static KitDllInfo InspectNative(string path, PEReader pe)
        {
            List<string> exports = ReadExports(pe);
            string sidecar = SidecarOf(path);
            KitInfo? manifest = null;
            if (File.Exists(sidecar))
            {
                try
                {
                    manifest = KitInfo.From(KitAssembly.Read(sidecar));
                }
                catch (Exception e) when (e is IOException or System.Text.Json.JsonException)
                {
                }
            }
            return new KitDllInfo
            {
                Path = path,
                Managed = false,
                AssemblyName = System.IO.Path.GetFileNameWithoutExtension(path),
                Exports = exports,
                Manifest = manifest,
                ScriptModule = exports.Contains(NativeScriptModuleExport),
                Platform = manifest?.Platform ?? KitPlatform.Runtime,
                PlatformSource = manifest is not null ? "sidecar" : "ask",
            };
        }

        private static List<string> ReadExports(PEReader pe)
        {
            List<string> names = new();
            DirectoryEntry directory = pe.PEHeaders.PEHeader?.ExportTableDirectory ?? default;
            if (directory.RelativeVirtualAddress == 0 || directory.Size == 0)
                return names;
            BlobReader table = pe.GetSectionData(directory.RelativeVirtualAddress).GetReader();
            table.Offset = 24;
            int count = table.ReadInt32();
            table.Offset = 32;
            int namesRva = table.ReadInt32();
            BlobReader pointers = pe.GetSectionData(namesRva).GetReader();
            for (int i = 0; i < count && pointers.RemainingBytes >= 4; i++)
            {
                int nameRva = pointers.ReadInt32();
                BlobReader text = pe.GetSectionData(nameRva).GetReader();
                StringBuilder name = new();
                while (text.RemainingBytes > 0)
                {
                    byte c = text.ReadByte();
                    if (c == 0)
                        break;
                    name.Append((char)c);
                }
                names.Add(name.ToString());
            }
            return names;
        }
    }
}
