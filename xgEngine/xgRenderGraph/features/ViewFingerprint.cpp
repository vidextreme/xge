// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "ViewFingerprint.h"
#include <cstring>
#include <type_traits>
#include <vector>

namespace xg {
    namespace
    {
        class Hasher
        {
        public:
            void Bytes(const void* data, size_t size)
            {
                const uint8_t* bytes = static_cast<const uint8_t*>(data);
                for (; size >= sizeof(uint64_t); size -= sizeof(uint64_t), bytes += sizeof(uint64_t))
                {
                    uint64_t word;
                    std::memcpy(&word, bytes, sizeof(word));
                    Mix(word);
                }
                uint64_t rest = 0;
                std::memcpy(&rest, bytes, size);
                Mix(rest);
            }

            template<typename T>
            void Value(const T& value)
            {
                static_assert(std::is_trivially_copyable_v<T>);
                Bytes(&value, sizeof(value));
            }

            template<typename T>
            void List(const std::vector<T>& values)
            {
                static_assert(std::is_trivially_copyable_v<T>);
                Value(values.size());
                if (!values.empty())
                    Bytes(values.data(), values.size() * sizeof(T));
            }

            uint64_t Result() const { return _hash; }

        private:
            void Mix(uint64_t word)
            {
                _hash = (_hash ^ word) * 0x9E3779B97F4A7C15ull;
                _hash ^= _hash >> 32;
            }

            uint64_t _hash = 0xCBF29CE484222325ull;
        };
    }

    // Every camera counts: render textures the view's materials sample are drawn through them.
    uint64_t ViewFingerprint(const RenderViewState& view, RenderResources& resources, uint64_t resourceVersion, bool sceneOnly)
    {
        Hasher hash;
        hash.Value(resourceVersion);
        hash.Value(view.Width);
        hash.Value(view.Height);
        hash.Value(view.Camera);
        hash.Value(view.OrthographicSize);
        hash.Value(view.Flags);
        hash.Value(view.Texture);
        hash.Value(view.Mode);
        hash.Value(view.World);
        hash.Value(view.StageFeature);
        hash.Value(view.StageMode);
        hash.List(view.Draws);
        hash.Value(view.MaterialChanges.Version);
        hash.Value(sceneOnly ? uint64_t{ 0 } : view.UI.Version);

        const RenderWorld& world = resources.WorldOf(view);
        hash.Value(world.Changes.Version);
        hash.List(world.Lights);
        hash.Value(world.HasEnvironment);
        if (world.HasEnvironment)
            hash.Value(world.Environment);
        hash.List(resources.Cameras);
        if (!sceneOnly)
        {
            hash.List(resources.DebugLines);
            hash.Value(resources.UISurfaceVersion);
        }
        hash.Value(resources.ClearColor);
        return hash.Result();
    }

}
