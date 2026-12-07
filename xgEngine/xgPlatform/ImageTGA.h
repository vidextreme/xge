// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cstddef>
#include <cstdint>
#include "xgImage.h"

namespace xg::detail {

    // Decodes a Truevision TGA file (color-mapped, true-color or grayscale, raw or RLE) into top-down RGBA8.
    // The pixels are allocated with malloc, so FreeImageRGBA releases them. Returns false on malformed data.
    bool DecodeTGA(const uint8_t* data, size_t size, ImageRGBA* image);

} // namespace xg::detail
