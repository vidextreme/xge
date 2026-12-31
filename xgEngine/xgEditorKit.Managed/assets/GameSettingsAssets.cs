// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace xg.editor
{
    // The player-facing settings of a project, as the player reads them: the scene it opens, its window, the render tier
    // and pipeline, the physics, audio and navigation settings (the JSON tables xge reads, ToConfigTable of their
    // ProjectSettings classes), how the window starts and the game's version.
    public sealed record GameSettingsData
    {
        public string StartScene { get; init; } = string.Empty;
        public string WindowTitle { get; init; } = string.Empty;
        // The image the game's icon is made from. Not in the file: the build puts the icon into the game's program.
        public string Icon { get; init; } = string.Empty;
        public int WindowWidth { get; init; } = GameSettingsFile.DefaultWidth;
        public int WindowHeight { get; init; } = GameSettingsFile.DefaultHeight;
        public string RenderTier { get; init; } = string.Empty;
        public string RenderPipeline { get; init; } = string.Empty;
        public string PhysicsJSON { get; init; } = string.Empty;
        public string AudioJSON { get; init; } = string.Empty;
        public string NavigationJSON { get; init; } = string.Empty;
        public string DispatchJSON { get; init; } = string.Empty;
        // Empty = the engine's look, made for 1920 x 1080.
        public string UIJSON { get; init; } = string.Empty;
        // window, maximised or fullscreen.
        public string StartsAs { get; init; } = GameSettingsFile.StartsAsWindow;
        public string Version { get; init; } = string.Empty;
        public int BuildNumber { get; init; }
        // The edge in texels of the texture for point and spot light shadows; 0 = they cast none.
        public int LightShadowAtlas { get; init; } = GameSettingsFile.DefaultLightShadowAtlas;
        // The width in texels of the texture the sun's cascades share.
        public int ShadowResolution { get; init; } = GameSettingsFile.DefaultShadowResolution;
        public SoftShadows SoftShadows { get; init; } = SoftShadows.ByQualityTier;
        public AntiAliasing AntiAliasing { get; init; } = AntiAliasing.ByQualityTier;
        // The project's default mood by asset GUID; empty = none.
        public string RenderMood { get; init; } = string.Empty;
    }

    // GameSettings.xgs: the encoded GameSettingsData the player reads from its data folder (xgBase/public/xgGameSettings.h),
    // so its settings can't be changed outside the build. A chunk file of kind "XGS " with file-level chunks:
    //   GSHD  48 bytes: layout version, window width, height, render tier (0 none, 1 low, 2 medium, 3 high),
    //         start scene GUID (Hi, Lo), render pipeline GUID (Hi, Lo); zero GUIDs = none
    //   GSTX  the window title (UTF-8)
    //   GSPH  the physics settings table (JSON text)
    //   GSAU  the audio settings table (JSON text; optional)
    //   GSNV  the navigation settings table (JSON text; optional)
    //   GSDP  the default Dispatch Graph: { "graph": GUID } (JSON text; optional)
    //   GSUI  the UI settings: theme, reference size, fallback fonts (JSON text; optional)
    //   GSPL  how the window starts, the version, the build number, the light shadow atlas, the shadow
    //         resolution, the soft shadows, the anti-aliasing and the default mood (JSON text; optional)
    public static class GameSettingsFile
    {
        public const string FileName = "GameSettings.xgs";
        public const int LayoutVersion = 1;
        public const int HeaderSize = 48;
        public const int DefaultWidth = 1280;
        public const int DefaultHeight = 720;
        public const int DefaultLightShadowAtlas = 4096;
        public const int DefaultShadowResolution = 2048;
        public const string StartsAsWindow = "window";
        public const string StartsAsMaximised = "maximised";
        public const string StartsAsFullscreen = "fullscreen";

        public static readonly uint Kind = ChunkTag.Make("XGS ");
        public static readonly uint HeaderChunk = ChunkTag.Make("GSHD");
        public static readonly uint TitleChunk = ChunkTag.Make("GSTX");
        public static readonly uint PhysicsChunk = ChunkTag.Make("GSPH");
        public static readonly uint AudioChunk = ChunkTag.Make("GSAU");
        public static readonly uint NavigationChunk = ChunkTag.Make("GSNV");
        public static readonly uint DispatchChunk = ChunkTag.Make("GSDP");
        public static readonly uint UIChunk = ChunkTag.Make("GSUI");
        public static readonly uint PlayerChunk = ChunkTag.Make("GSPL");

        private static readonly string[] _tiers = { "", "low", "medium", "high" };

        public static byte[] ToBytes(GameSettingsData settings)
        {
            byte[] header = new byte[HeaderSize];
            Span<byte> span = header;
            BinaryPrimitives.WriteInt32LittleEndian(span, LayoutVersion);
            BinaryPrimitives.WriteInt32LittleEndian(span[4..], settings.WindowWidth);
            BinaryPrimitives.WriteInt32LittleEndian(span[8..], settings.WindowHeight);
            BinaryPrimitives.WriteUInt32LittleEndian(span[12..], TierIndex(settings.RenderTier));
            WriteGuid(span[16..], settings.StartScene);
            WriteGuid(span[32..], settings.RenderPipeline);
            ChunkFile file = new()
            {
                Kind = Kind,
                FileGuid = new string('0', 32),
                Chunks =
                {
                    new ChunkData(HeaderChunk, header),
                    new ChunkData(TitleChunk, Encoding.UTF8.GetBytes(settings.WindowTitle)),
                    new ChunkData(PhysicsChunk, Encoding.UTF8.GetBytes(settings.PhysicsJSON)),
                },
            };
            if (settings.AudioJSON.Length > 0)
                file.Chunks.Add(new ChunkData(AudioChunk, Encoding.UTF8.GetBytes(settings.AudioJSON)));
            if (settings.NavigationJSON.Length > 0)
                file.Chunks.Add(new ChunkData(NavigationChunk, Encoding.UTF8.GetBytes(settings.NavigationJSON)));
            if (settings.DispatchJSON.Length > 0)
                file.Chunks.Add(new ChunkData(DispatchChunk, Encoding.UTF8.GetBytes(settings.DispatchJSON)));
            if (settings.UIJSON.Length > 0)
                file.Chunks.Add(new ChunkData(UIChunk, Encoding.UTF8.GetBytes(settings.UIJSON)));
            bool ownAtlas = settings.LightShadowAtlas != DefaultLightShadowAtlas;
            bool ownResolution = settings.ShadowResolution != DefaultShadowResolution;
            if (settings.StartsAs != StartsAsWindow || settings.Version.Length > 0 || settings.BuildNumber != 0 || ownAtlas || ownResolution || settings.SoftShadows != SoftShadows.ByQualityTier
                || settings.AntiAliasing != AntiAliasing.ByQualityTier || settings.RenderMood.Length > 0)
            {
                JsonObject player = new() { ["startsAs"] = settings.StartsAs, ["version"] = settings.Version, ["buildNumber"] = settings.BuildNumber };
                if (ownAtlas)
                    player["lightShadowAtlas"] = settings.LightShadowAtlas;
                if (ownResolution)
                    player["shadowResolution"] = settings.ShadowResolution;
                if (settings.SoftShadows != SoftShadows.ByQualityTier)
                    player["softShadows"] = (int)settings.SoftShadows;
                if (settings.AntiAliasing != AntiAliasing.ByQualityTier)
                    player["antiAliasing"] = (int)settings.AntiAliasing;
                if (settings.RenderMood.Length > 0)
                    player["renderMood"] = settings.RenderMood;
                file.Chunks.Add(new ChunkData(PlayerChunk, Encoding.UTF8.GetBytes(player.ToJsonString())));
            }
            return file.ToBytes();
        }

        // Throws InvalidDataException for anything that isn't a GameSettings.xgs of a supported layout.
        public static GameSettingsData Parse(ReadOnlySpan<byte> data)
        {
            ChunkFile file = ChunkFile.Parse(data);
            if (file.Kind != Kind)
                throw new InvalidDataException($"Not a game settings file (kind {ChunkTag.Name(file.Kind)})");
            ChunkData header = file.Chunks.FirstOrDefault(c => c.Type == HeaderChunk) ?? throw new InvalidDataException("The game settings have no GSHD chunk");
            if (header.Data.Length < HeaderSize)
                throw new InvalidDataException("The game settings header is truncated");
            ReadOnlySpan<byte> span = header.Data;
            int version = BinaryPrimitives.ReadInt32LittleEndian(span);
            if (version < 1 || version > LayoutVersion)
                throw new InvalidDataException($"Unsupported game settings layout {version}");
            uint tier = BinaryPrimitives.ReadUInt32LittleEndian(span[12..]);
            JsonObject player = PlayerTable(Text(file, PlayerChunk));
            return new GameSettingsData
            {
                WindowWidth = BinaryPrimitives.ReadInt32LittleEndian(span[4..]),
                WindowHeight = BinaryPrimitives.ReadInt32LittleEndian(span[8..]),
                RenderTier = tier < _tiers.Length ? _tiers[tier] : string.Empty,
                StartScene = ReadGuid(span[16..]),
                RenderPipeline = ReadGuid(span[32..]),
                WindowTitle = Text(file, TitleChunk),
                PhysicsJSON = Text(file, PhysicsChunk),
                AudioJSON = Text(file, AudioChunk),
                NavigationJSON = Text(file, NavigationChunk),
                DispatchJSON = Text(file, DispatchChunk),
                UIJSON = Text(file, UIChunk),
                StartsAs = player["startsAs"]?.GetValue<string>() ?? StartsAsWindow,
                Version = player["version"]?.GetValue<string>() ?? string.Empty,
                BuildNumber = player["buildNumber"]?.GetValue<int>() ?? 0,
                LightShadowAtlas = player["lightShadowAtlas"]?.GetValue<int>() ?? DefaultLightShadowAtlas,
                ShadowResolution = player["shadowResolution"]?.GetValue<int>() ?? DefaultShadowResolution,
                SoftShadows = (SoftShadows)(player["softShadows"]?.GetValue<int>() ?? 0),
                AntiAliasing = (AntiAliasing)(player["antiAliasing"]?.GetValue<int>() ?? 0),
                RenderMood = player["renderMood"]?.GetValue<string>() ?? string.Empty,
            };
        }

        private static JsonObject PlayerTable(string text)
        {
            try
            {
                return text.Length > 0 && JsonNode.Parse(text) is JsonObject table ? table : new JsonObject();
            }
            catch (JsonException e)
            {
                throw new InvalidDataException($"The game settings' GSPL chunk can't be read: {e.Message}");
            }
        }

        private static string Text(ChunkFile file, uint type) =>
            file.Chunks.FirstOrDefault(c => c.Type == type) is { } chunk ? Encoding.UTF8.GetString(chunk.Data) : string.Empty;

        private static uint TierIndex(string tier)
        {
            int index = Array.IndexOf(_tiers, tier.Trim().ToLowerInvariant());
            return index < 0 ? 0u : (uint)index;
        }

        private static void WriteGuid(Span<byte> target, string guid)
        {
            if (!AssetMeta.IsValidGuid(guid))
                return;
            BinaryPrimitives.WriteUInt64LittleEndian(target, ulong.Parse(guid.AsSpan(0, 16), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
            BinaryPrimitives.WriteUInt64LittleEndian(target[8..], ulong.Parse(guid.AsSpan(16, 16), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
        }

        private static string ReadGuid(ReadOnlySpan<byte> data)
        {
            ulong hi = BinaryPrimitives.ReadUInt64LittleEndian(data);
            ulong lo = BinaryPrimitives.ReadUInt64LittleEndian(data[8..]);
            return hi == 0 && lo == 0 ? string.Empty : $"{hi:x16}{lo:x16}";
        }
    }
}
