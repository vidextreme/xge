// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "xgImage.h"
#include "ImageTGA.h"

#include <SDL3/SDL.h>
#include <cstdlib>
#include <cstring>

namespace xg {

    namespace {

        bool HasExtension(const char* path, const char* extension)
        {
            const size_t pathLength = std::strlen(path);
            const size_t extensionLength = std::strlen(extension);
            if (pathLength < extensionLength)
                return false;
            return SDL_strcasecmp(path + pathLength - extensionLength, extension) == 0;
        }

        bool LoadTGA(const char* path, ImageRGBA* image)
        {
            size_t size = 0;
            void* data = SDL_LoadFile(path, &size);
            if (!data)
                return false;
            const bool decoded = detail::DecodeTGA(static_cast<const uint8_t*>(data), size, image);
            SDL_free(data);
            return decoded;
        }

    } // namespace

    XG_API bool SaveImagePNG(const char* path, const uint8_t* rgba, int width, int height)
    {
        if (!path || !rgba || width <= 0 || height <= 0)
            return false;
        SDL_Surface* surface = SDL_CreateSurfaceFrom(width, height, SDL_PIXELFORMAT_RGBA32, const_cast<uint8_t*>(rgba), width * 4);
        if (!surface)
            return false;
        const bool saved = SDL_SavePNG(surface, path);
        SDL_DestroySurface(surface);
        return saved;
    }

    XG_API bool LoadImageRGBA(const char* path, ImageRGBA* image)
    {
        if (!image)
            return false;
        *image = {};
        if (!path)
            return false;
        if (HasExtension(path, ".tga"))
            return LoadTGA(path, image);

        SDL_Surface* loaded = SDL_LoadSurface(path);
        if (!loaded)
            return false;
        SDL_Surface* rgba = SDL_ConvertSurface(loaded, SDL_PIXELFORMAT_RGBA32);
        SDL_DestroySurface(loaded);
        if (!rgba)
            return false;

        const size_t rowBytes = static_cast<size_t>(rgba->w) * 4;
        uint8_t* pixels = static_cast<uint8_t*>(std::malloc(rowBytes * static_cast<size_t>(rgba->h)));
        if (pixels)
        {
            for (int y = 0; y < rgba->h; ++y)
                std::memcpy(pixels + rowBytes * y, static_cast<const uint8_t*>(rgba->pixels) + static_cast<size_t>(rgba->pitch) * y, rowBytes);
            image->Width = rgba->w;
            image->Height = rgba->h;
            image->Pixels = pixels;
        }
        SDL_DestroySurface(rgba);
        return pixels != nullptr;
    }

    XG_API void FreeImageRGBA(ImageRGBA* image)
    {
        if (!image)
            return;
        std::free(image->Pixels);
        *image = {};
    }

} // namespace xg
