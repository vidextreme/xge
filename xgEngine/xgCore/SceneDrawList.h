// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The scene's draws in slots that stay a draw's own for as long as it exists. The systems that make draws own slots and set
// them when a draw changes; Submit sends the renderer only those (Renderer::UpdateSceneDraws).
#pragma once
#include <cstddef>
#include <cstdint>
#include <vector>
#include "xgRenderer.h"

namespace xg
{
    class SceneDrawList
    {
    public:
        // Forgets every slot, for a renderer that has none of them.
        void Reset()
        {
            _free.clear();
            _slots.clear();
            _draws.clear();
            _owners.clear();
            _total = 0;
            _live = 0;
            _resized = true;
        }

        // Makes slots hold exactly these draws, in order: the first ones keep their slot, more are added at the end and what
        // is left over is freed. owner: the actor they belong to (0: none).
        void Assign(std::vector<uint32_t>& slots, const SceneDraw* draws, size_t count, uint64_t owner = 0)
        {
            while (slots.size() > count)
            {
                Free(slots.back());
                slots.pop_back();
            }
            while (slots.size() < count)
                slots.push_back(Allocate());
            for (size_t i = 0; i < count; ++i)
            {
                Set(slots[i], draws[i]);
                _owners[slots[i]] = owner;
            }
        }

        uint32_t Live() const { return _live; }
        uint32_t Total() const { return _total; }
        // The actor a slot's draw belongs to (0: none).
        uint64_t OwnerOf(uint32_t slot) const { return slot < _owners.size() ? _owners[slot] : 0; }
        // The changes since the last Submit, in the order they were made (a slot can come up more than once).
        const std::vector<uint32_t>& ChangedSlots() const { return _slots; }
        const std::vector<SceneDraw>& ChangedDraws() const { return _draws; }

        void Submit(Renderer& renderer)
        {
            if (Compact())
                renderer.UpdateSceneDraws(_slots.data(), _draws.data(), static_cast<uint32_t>(_slots.size()), _total);
            _slots.clear();
            _draws.clear();
        }

        // Drops all slots once none is in use. Returns whether there is anything to send.
        bool Compact()
        {
            if (_live == 0 && _total != 0)
                Reset();
            const bool send = _resized || !_slots.empty();
            _resized = false;
            return send;
        }

    private:
        uint32_t Allocate()
        {
            ++_live;
            if (_free.empty())
            {
                _resized = true;
                _owners.push_back(0);
                return _total++;
            }
            const uint32_t slot = _free.back();
            _free.pop_back();
            return slot;
        }

        void Free(uint32_t slot)
        {
            --_live;
            _free.push_back(slot);
            _owners[slot] = 0;
            Set(slot, SceneDraw{});
        }

        void Set(uint32_t slot, const SceneDraw& draw)
        {
            _slots.push_back(slot);
            _draws.push_back(draw);
        }

        std::vector<uint32_t> _free;
        std::vector<uint32_t> _slots;
        std::vector<SceneDraw> _draws;
        std::vector<uint64_t> _owners;
        uint32_t _total = 0;
        uint32_t _live = 0;
        bool _resized = false;
    };
}
