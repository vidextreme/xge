// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <atomic>
#include "xgComponentData.h"

namespace xg
{
    // Dense, swap-and-pop pool of fixed-stride elements keyed by ActorID, with a reference count and change version per
    // element. Listeners hear about adds, removals, moves and swaps so systems can keep parallel columns. A partitioned
    // pool keeps the elements of active actors in [0, ActiveCount) and those of inactive actors after them.
    class ComponentPool
    {
    public:
        ComponentPool(uint32_t size, uint32_t align, bool partitioned = true);
        ~ComponentPool();

        ComponentPool(const ComponentPool&) = delete;
        ComponentPool& operator=(const ComponentPool&) = delete;

        int32_t Find(ActorID actor) const;
        // Returns the actor's slot, creating a zero-filled element (version stamped) when it has none.
        uint32_t Add(ActorID actor, uint64_t version, bool* created, bool active = true);
        void RemoveAt(uint32_t slot);
        void Clear();
        // Moves the actor's element across the active boundary. Returns true when it moved.
        bool SetActive(ActorID actor, bool active);

        inline uint32_t Count() const { return static_cast<uint32_t>(_owners.size()); }
        inline uint32_t ActiveCount() const { return _partitioned ? _activeCount : Count(); }
        inline bool Partitioned() const { return _partitioned; }
        inline void SetActiveCount(uint32_t count) { _activeCount = count < Count() ? count : Count(); }
        inline uint32_t Size() const { return _size; }
        inline uint32_t Align() const { return _align; }
        inline uint32_t Stride() const { return _stride; }
        inline void* Data(uint32_t slot) { return _data + static_cast<size_t>(slot) * _stride; }
        inline void* Dense() { return _data; }
        inline const ActorID* Owners() const { return _owners.data(); }
        inline ActorID Owner(uint32_t slot) const { return _owners[slot]; }
        inline uint32_t& RefCount(uint32_t slot) { return _refCounts[slot]; }
        inline uint64_t Version(uint32_t slot) const { return _versions[slot]; }
        inline void Stamp(uint32_t slot, uint64_t version) { _versions[slot] = version; }
        void StampAll(uint64_t version);

        // Touched elements (ComponentDataRegistry::TakeTouched), tracked from the first TakeTouched on, which returns every
        // slot. Touching is safe from any thread that may read the pool.
        void Touch(uint32_t slot);
        void TouchAll();
        uint32_t TakeTouched(uint32_t* outSlots, uint32_t capacity);

        void AddListener(const DataPoolListener& listener);
        void RemoveListener(const DataPoolListener& listener);
        // Moves this pool's listeners to other (used when a pool is replaced by a migrated one).
        void MoveListenersTo(ComponentPool& other);
        // Appends an element without notifying listeners (migration), keeping the reference count and version.
        uint32_t AppendRaw(ActorID actor, uint32_t refCount, uint64_t version);

    private:
        void Reserve(uint32_t capacity);
        void Swap(uint32_t a, uint32_t b);
        // The listeners to call now: a copy only when there are more than fit inline (a listener may add or remove others).
        struct Listeners
        {
            DataPoolListener Inline[4];
            std::vector<DataPoolListener> Heap;
            uint32_t Count = 0;
            const DataPoolListener* begin() const { return Heap.empty() ? Inline : Heap.data(); }
            const DataPoolListener* end() const { return begin() + Count; }
        };
        Listeners ListenerSnapshot() const
        {
            Listeners copy;
            copy.Count = static_cast<uint32_t>(_listeners.size());
            if (copy.Count <= 4)
                std::copy(_listeners.begin(), _listeners.end(), copy.Inline);
            else
                copy.Heap = _listeners;
            return copy;
        }

        uint32_t _size = 0;
        uint32_t _align = 0;
        uint32_t _stride = 0;
        uint32_t _capacity = 0;
        uint32_t _activeCount = 0;
        bool _partitioned = true;
        uint8_t* _data = nullptr;
        std::vector<uint8_t> _scratch;
        std::vector<ActorID> _owners;
        std::vector<uint32_t> _refCounts;
        std::vector<uint64_t> _versions;
        std::vector<uint8_t> _touched;
        std::atomic<bool> _anyTouched = false;
        bool _tracking = false;
        std::unordered_map<ActorID, uint32_t> _slots;
        std::vector<DataPoolListener> _listeners;
    };
}
