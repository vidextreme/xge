// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cstdint>
#include <cstring>
#include <string>
#include "xgChunkFile.h"
#include "xgResources.h"

namespace xg
{
    // GameSettings.xgs: a project's player-facing settings, encoded by the editor (xgEditorKit.Managed GameSettingsFile)
    // into the player's data folder, so they can't be changed outside the build. A chunk file of kind "XGS " with
    // file-level chunks GSHD (GameSettingsHeader), GSTX (window title, UTF-8), GSPH (the physics settings table, JSON),
    // GSAU (the audio settings table, JSON; optional), GSNV (the navigation settings table, JSON; optional), GSDP (the default Dispatch Graph as "graph", JSON; optional), GSUI (theme, referenceWidth, referenceHeight and fallbackFonts,
    // JSON; optional) and GSPL (startsAs, version, buildNumber, lightShadowAtlas, softShadows, antiAliasing and renderMood, JSON; optional).
    inline constexpr const char* GameSettingsFileName = "GameSettings.xgs";
    inline constexpr uint32_t GameSettingsKind = MakeChunkTag('X', 'G', 'S', ' ');
    inline constexpr uint32_t GameSettingsHeaderChunk = MakeChunkTag('G', 'S', 'H', 'D');
    inline constexpr uint32_t GameSettingsTitleChunk = MakeChunkTag('G', 'S', 'T', 'X');
    inline constexpr uint32_t GameSettingsPhysicsChunk = MakeChunkTag('G', 'S', 'P', 'H');
    inline constexpr uint32_t GameSettingsAudioChunk = MakeChunkTag('G', 'S', 'A', 'U');
    inline constexpr uint32_t GameSettingsNavigationChunk = MakeChunkTag('G', 'S', 'N', 'V');
    inline constexpr uint32_t GameSettingsDispatchChunk = MakeChunkTag('G', 'S', 'D', 'P');
    inline constexpr uint32_t GameSettingsUIChunk = MakeChunkTag('G', 'S', 'U', 'I');
    inline constexpr uint32_t GameSettingsPlayerChunk = MakeChunkTag('G', 'S', 'P', 'L');
    inline constexpr int32_t GameSettingsLayoutVersion = 1;

    struct GameSettingsHeader
    {
        int32_t LayoutVersion;
        int32_t WindowWidth;
        int32_t WindowHeight;
        // 0 none, 1 low, 2 medium, 3 high.
        uint32_t RenderTier;
        ResourceGUID StartScene;
        ResourceGUID RenderPipeline;
    };
    static_assert(sizeof(GameSettingsHeader) == 48, "GameSettingsHeader is a file format");

    struct GameSettings
    {
        GameSettingsHeader Header = {};
        std::string WindowTitle;
        std::string PhysicsJSON;
        std::string AudioJSON;
        std::string NavigationJSON;
        std::string DispatchJSON;
        std::string UIJSON;
        std::string PlayerJSON;
    };

    inline const char* GameSettingsTierName(uint32_t tier)
    {
        switch (tier)
        {
        case 1: return "low";
        case 2: return "medium";
        case 3: return "high";
        default: return nullptr;
        }
    }

    // Reads an encoded GameSettings.xgs. Returns false for anything that isn't one of a supported layout.
    inline bool ReadGameSettings(const void* bytes, uint64_t size, GameSettings& out)
    {
        ChunkFileHeader file;
        if (ValidateChunkFile(bytes, size, &file) != ChunkFileStatus::Valid || file.Kind != GameSettingsKind)
            return false;
        const uint8_t* data = static_cast<const uint8_t*>(bytes);
        ChunkView chunk;
        if (!FindChunk(bytes, size, nullptr, GameSettingsHeaderChunk, &chunk) || chunk.Size < sizeof(GameSettingsHeader))
            return false;
        std::memcpy(&out.Header, data + chunk.Offset, sizeof(GameSettingsHeader));
        if (out.Header.LayoutVersion < 1 || out.Header.LayoutVersion > GameSettingsLayoutVersion)
            return false;
        out.WindowTitle.clear();
        out.PhysicsJSON.clear();
        out.AudioJSON.clear();
        out.NavigationJSON.clear();
        out.DispatchJSON.clear();
        out.UIJSON.clear();
        out.PlayerJSON.clear();
        if (FindChunk(bytes, size, nullptr, GameSettingsTitleChunk, &chunk))
            out.WindowTitle.assign(reinterpret_cast<const char*>(data + chunk.Offset), static_cast<size_t>(chunk.Size));
        if (FindChunk(bytes, size, nullptr, GameSettingsPhysicsChunk, &chunk))
            out.PhysicsJSON.assign(reinterpret_cast<const char*>(data + chunk.Offset), static_cast<size_t>(chunk.Size));
        if (FindChunk(bytes, size, nullptr, GameSettingsAudioChunk, &chunk))
            out.AudioJSON.assign(reinterpret_cast<const char*>(data + chunk.Offset), static_cast<size_t>(chunk.Size));
        if (FindChunk(bytes, size, nullptr, GameSettingsNavigationChunk, &chunk))
            out.NavigationJSON.assign(reinterpret_cast<const char*>(data + chunk.Offset), static_cast<size_t>(chunk.Size));
        if (FindChunk(bytes, size, nullptr, GameSettingsDispatchChunk, &chunk))
            out.DispatchJSON.assign(reinterpret_cast<const char*>(data + chunk.Offset), static_cast<size_t>(chunk.Size));
        if (FindChunk(bytes, size, nullptr, GameSettingsUIChunk, &chunk))
            out.UIJSON.assign(reinterpret_cast<const char*>(data + chunk.Offset), static_cast<size_t>(chunk.Size));
        if (FindChunk(bytes, size, nullptr, GameSettingsPlayerChunk, &chunk))
            out.PlayerJSON.assign(reinterpret_cast<const char*>(data + chunk.Offset), static_cast<size_t>(chunk.Size));
        return true;
    }
}
