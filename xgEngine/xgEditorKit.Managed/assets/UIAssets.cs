// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using xg.ui;

namespace xg.editor
{
    // The files of UI Documents (.xui) and UI Themes (.xut): JSON with an embedded meta.
    public static class UIAssetFiles
    {
        public static bool IsDocument(string path) => Path.GetExtension(path).Equals(UIFiles.DocumentExtension, StringComparison.OrdinalIgnoreCase);
        public static bool IsTheme(string path) => Path.GetExtension(path).Equals(UIFiles.ThemeExtension, StringComparison.OrdinalIgnoreCase);

        public static string ToText(JsonObject json) => json.ToJsonString(JSONFile.Options) + "\r\n";
    }

    // Builds .xui into Library/Data/UIDocuments/<guid>.xdi and .xut into Library/Data/UIThemes/<guid>.xdw: one item with the
    // JSON the game reads (no meta).
    public static class UIAssets
    {
        public const string DocumentItemKind = "uidocument";
        public const string ThemeItemKind = "uitheme";

        public static readonly uint SourceChunk = ChunkTag.Make("SRCT");
        public static readonly uint JSONChunk = ChunkTag.Make(UIFiles.JSONChunkName);

        public static void Register(AssetPipeline pipeline)
        {
            pipeline.Register(new Importer("uidocument.xui", "UIDocuments", UIFiles.DocumentExtension, ".xri", "XRI ", "." + UIFiles.DocumentDataExtension, DocumentItemKind, text =>
            {
                UIDocumentData data = UIDocumentData.Parse(text);
                return (data.Write(false), UICheck.Issues(data));
            }));
            pipeline.Register(new Processor("uidocument.pack", ".xri", "." + UIFiles.DocumentDataExtension, "XDI "));
            pipeline.Register(new Importer("uitheme.xut", "UIThemes", UIFiles.ThemeExtension, ".xrw", "XRW ", "." + UIFiles.ThemeDataExtension, ThemeItemKind, text =>
            {
                UIThemeData data = UIThemeData.Parse(text);
                return (data.Write(false), UICheck.Issues(data, UITheme.Create(data, _ => null)));
            }));
            pipeline.Register(new Processor("uitheme.pack", ".xrw", "." + UIFiles.ThemeDataExtension, "XDW "));
        }

        private sealed class Importer(string id, string folder, string source, string raw, string rawKind, string data, string item,
            Func<string, (JsonObject Content, List<UIIssue> Issues)> read) : IAssetImporter
        {
            public string Id => id;
            public int Version => 1;
            public string DataFolder => folder;
            public string DataExtension => data;

            public bool Accepts(string extension) => extension.Equals(source, StringComparison.OrdinalIgnoreCase);

            public string? HashSource(string sourcePath)
            {
                try
                {
                    return Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(read(File.ReadAllText(sourcePath)).Content.ToJsonString())));
                }
                catch (Exception e) when (e is IOException or JsonException or InvalidDataException or InvalidOperationException)
                {
                    return null;
                }
            }

            public IReadOnlyList<AssetDataFile> Import(string sourcePath, JsonObject settings)
            {
                try
                {
                    (JsonObject content, List<UIIssue> issues) = read(File.ReadAllText(sourcePath));
                    if (issues.FirstOrDefault(i => i.Error) is { Error: true } issue)
                        throw new InvalidDataException(issue.ToString());
                    AssetDataItem packed = new(item, string.Empty, new List<ChunkData> { new(SourceChunk, Encoding.UTF8.GetBytes(content.ToJsonString())) });
                    return new[] { new AssetDataFile(raw, ChunkTag.Make(rawKind), new List<AssetDataItem> { packed }, Store: false) };
                }
                catch (Exception e) when (e is JsonException or InvalidOperationException)
                {
                    throw new InvalidDataException($"Invalid JSON: {e.Message}");
                }
            }
        }

        private sealed class Processor(string id, string raw, string data, string kind) : IAssetProcessor
        {
            public string Id => id;
            public int Version => 1;

            public bool Accepts(string rawExtension) => rawExtension.Equals(raw, StringComparison.OrdinalIgnoreCase);

            public AssetDataFile Process(AssetDataFile file, JsonObject settings) => new(data, ChunkTag.Make(kind),
                file.Items.Select(item => new AssetDataItem(item.Kind, item.Path, new List<ChunkData> { new(JSONChunk, item.Chunks.First(c => c.Type == SourceChunk).Data) })).ToList(),
                Tags: new List<string>());
        }
    }

    // Builds .ttf into Library/Data/Fonts/<guid>.xde: FNHD (layout version, FontLetters, the GUID of its bold font or zero) and
    // FNTF (the file), read by the game's UI.
    // How a font's letters are kept on the graphics card.
    public enum FontLetters
    {
        // Distance fields where they help: in the scene, with an outline or a shadow, and when letters grow.
        Automatic,
        // Pictures of each size: sharpest when small.
        Bitmap,
        // One distance field per letter for every size.
        DistanceField,
    }

    // The settings of a font, in its meta's process settings.
    public sealed record FontSettings(string Bold, FontLetters Letters)
    {
        public static FontSettings From(JsonObject process) => new(FontAssets.BoldOf(process),
            process["font"]?[FontAssets.LettersKey] is JsonValue value && value.TryGetValue(out string? text) && Enum.TryParse(text, true, out FontLetters letters) && Enum.IsDefined(letters) ? letters : FontLetters.Automatic);

        public void WriteTo(JsonObject process)
        {
            process["font"] ??= new JsonObject();
            process["font"]![FontAssets.BoldKey] = Bold;
            process["font"]![FontAssets.LettersKey] = JsonNamingPolicy.CamelCase.ConvertName(Letters.ToString());
        }
    }

    public static class FontAssets
    {
        public const string ItemKind = "font";
        public const string Extension = ".ttf";
        public const string BoldKey = "bold";
        public const string LettersKey = "letters";
        public const int LayoutVersion = 1;

        public static readonly uint HeaderChunk = ChunkTag.Make("FNHD");
        public static readonly uint FileChunk = ChunkTag.Make("FNTF");

        public static bool IsFont(string path) => Path.GetExtension(path).Equals(Extension, StringComparison.OrdinalIgnoreCase);

        public static void Register(AssetPipeline pipeline)
        {
            pipeline.Register(new Importer());
            pipeline.Register(new Processor());
        }

        // Why the engine can't use the file, or null.
        public static string? Problem(ReadOnlySpan<byte> file)
        {
            if (file.Length < 12)
                return "This isn't a font file";
            uint magic = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(file);
            if (magic == 0x4F54544F)
                return "Fonts with PostScript outlines (OTTO) can't be used; convert it to TrueType outlines";
            if (magic == 0x74746366)
                return "Font collections (.ttc) can't be used; export the one font as .ttf";
            return magic is 0x00010000 or 0x74727565 ? null : "This isn't a TrueType font";
        }

        // The bold font of a font's process settings, as GUID text; empty for none.
        public static string BoldOf(JsonObject process) => process["font"]?[BoldKey] is JsonValue value && value.TryGetValue(out string? guid) ? guid : string.Empty;

        private sealed class Importer : IAssetImporter
        {
            public string Id => "font.ttf";
            public int Version => 1;
            public string DataFolder => "Fonts";
            public string DataExtension => ".xde";
            public bool Accepts(string extension) => extension.Equals(Extension, StringComparison.OrdinalIgnoreCase);

            public void WriteDefaultSettings(JsonObject import, JsonObject process) => new FontSettings(string.Empty, FontLetters.Automatic).WriteTo(process);

            public IReadOnlyList<AssetDataFile> Import(string sourcePath, JsonObject settings)
            {
                byte[] file = File.ReadAllBytes(sourcePath);
                if (Problem(file) is { } problem)
                    throw new InvalidDataException(problem);
                return new[] { new AssetDataFile(".xre", ChunkTag.Make("XRE "), new List<AssetDataItem> { new(ItemKind, string.Empty, new List<ChunkData> { new(FileChunk, file) }) }, Store: false) };
            }
        }

        private sealed class Processor : IAssetProcessor
        {
            public string Id => "font.pack";
            public int Version => 2;
            public bool Accepts(string rawExtension) => rawExtension.Equals(".xre", StringComparison.OrdinalIgnoreCase);

            public AssetDataFile Process(AssetDataFile raw, JsonObject settings)
            {
                byte[] header = new byte[24];
                BitConverter.TryWriteBytes(header.AsSpan(0), LayoutVersion);
                BitConverter.TryWriteBytes(header.AsSpan(4), (uint)FontSettings.From(settings).Letters);
                if (ResourceID.TryParse(BoldOf(settings), out ResourceID bold))
                {
                    BitConverter.TryWriteBytes(header.AsSpan(8), bold.File.Hi);
                    BitConverter.TryWriteBytes(header.AsSpan(16), bold.File.Lo);
                }
                return new AssetDataFile(".xde", ChunkTag.Make("XDE "), raw.Items.Select(item => new AssetDataItem(item.Kind, item.Path,
                    new List<ChunkData> { new(HeaderChunk, header), new(FileChunk, item.Chunks.First(c => c.Type == FileChunk).Data) })).ToList(), Tags: new List<string>());
            }
        }
    }
}
