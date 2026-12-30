// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cstdint>
#include <vector>
#include "xgNavigationBackend.h"
#include "xgResources.h"

namespace xg
{
    inline constexpr const char* NavmeshResourceType = "navmesh";
    inline constexpr uint32_t NavmeshFileMagic = 0x4D4E4758;
    inline constexpr uint32_t NavmeshFileLayout = 1;

    // A baked navmesh (.xcn asset, and the NVMS chunk of its .xdn data): this header, then for each tile a NavmeshFileTile
    // and its bytes, padded to 8.
    struct NavmeshFileHeader
    {
        uint32_t Magic;
        uint32_t Layout;
        NavigationPlane Plane;
        uint32_t AgentType;
        NavigationBuildSettings Settings;
        int32_t Capacity;
        int32_t TileCount;
        int32_t PolygonCount;
        int32_t ColliderCount;
        uint32_t Reserved;
        NavigationInputs Inputs;
    };
    static_assert(sizeof(NavmeshFileHeader) == 144, "NavmeshFileHeader is a file format");

    struct NavmeshFileTile
    {
        int32_t X;
        int32_t Z;
        int32_t Size;
        int32_t PolygonCount;
    };

    // Reads a file's header and finds its tiles; the bytes stay the caller's. False when they aren't a whole navmesh file.
    bool ReadNavmeshFile(const void* bytes, uint64_t size, NavmeshFileHeader& header, std::vector<std::pair<NavmeshFileTile, const uint8_t*>>& tiles);

    // Registers the "navmesh" resource type (synchronous): <file-guid>.xdn. The data is a std::vector<uint8_t>, the file's
    // bytes.
    ResourceTypeID RegisterNavmeshResources(ResourceSystem& resources, uint32_t moduleId);
}
