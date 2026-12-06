// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The generation-checked slot table behind the backends' handles: Id = generation << 20 | (index + 1). Entries live in
// blocks that never move, so Get may run on recording threads while one thread adds or removes other entries (the
// render thread, or AllocateTransient under its lock).
#pragma once
#include <atomic>
#include <cstdint>
#include <utility>
#include <vector>

namespace xg::rhi {

    template <typename T>
    class HandlePool
    {
    public:
        struct Entry
        {
            T Value{};
            uint32_t Generation = 1;
            bool Alive = false;
        };

        HandlePool() = default;
        HandlePool(const HandlePool&) = delete;
        HandlePool& operator=(const HandlePool&) = delete;

        ~HandlePool()
        {
            for (Entry*& block : _blocks)
            {
                delete[] block;
                block = nullptr;
            }
        }

        uint32_t Add(T value)
        {
            uint32_t index;
            const bool reused = !_free.empty();
            if (reused)
            {
                index = _free.back();
                _free.pop_back();
            }
            else
            {
                index = _count.load(std::memory_order_relaxed);
                if (index + 1 >= MaxEntries)
                    return 0;
                Entry*& block = _blocks[index / BlockSize];
                if (!block)
                    block = new Entry[BlockSize];
            }
            Entry& entry = At(index);
            entry.Value = std::move(value);
            entry.Alive = true;
            if (!reused)
                _count.store(index + 1, std::memory_order_release);
            return (entry.Generation << 20) | (index + 1);
        }

        T* Get(uint32_t id)
        {
            const uint32_t index = (id & 0xFFFFFu) - 1;
            if (id == 0 || index >= _count.load(std::memory_order_acquire))
                return nullptr;
            Entry& entry = At(index);
            if (!entry.Alive || entry.Generation != (id >> 20))
                return nullptr;
            return &entry.Value;
        }

        const T* Get(uint32_t id) const { return const_cast<HandlePool*>(this)->Get(id); }

        bool Remove(uint32_t id, T& value)
        {
            T* found = Get(id);
            if (!found)
                return false;
            const uint32_t index = (id & 0xFFFFFu) - 1;
            Entry& entry = At(index);
            value = std::move(*found);
            entry.Value = T();
            entry.Alive = false;
            entry.Generation = (entry.Generation + 1) & 0xFFFu;
            if (entry.Generation == 0)
                entry.Generation = 1;
            _free.push_back(index);
            return true;
        }

        // Calls f(T&) for every live entry.
        template <typename F>
        void ForEachAlive(F&& f)
        {
            const uint32_t count = _count.load(std::memory_order_acquire);
            for (uint32_t i = 0; i < count; ++i)
                if (Entry& entry = At(i); entry.Alive)
                    f(entry.Value);
        }

    private:
        static constexpr uint32_t BlockSize = 1024;
        static constexpr uint32_t MaxEntries = 1u << 20;

        Entry& At(uint32_t index) { return _blocks[index / BlockSize][index % BlockSize]; }

        Entry* _blocks[MaxEntries / BlockSize] = {};
        std::atomic<uint32_t> _count{ 0 };
        std::vector<uint32_t> _free;
    };

}
