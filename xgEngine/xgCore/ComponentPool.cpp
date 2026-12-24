// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "ComponentPool.h"
#include <cstring>
#include <new>

namespace xg
{
    ComponentPool::ComponentPool(uint32_t size, uint32_t align, bool partitioned)
        : _size(size)
        , _align(align ? align : 1)
        , _stride(DataStride(size, align ? align : 1))
        , _partitioned(partitioned)
    {}

    ComponentPool::~ComponentPool()
    {
        if (_data)
            ::operator delete(_data, std::align_val_t(_align));
    }

    int32_t ComponentPool::Find(ActorID actor) const
    {
        auto it = _slots.find(actor);
        return it != _slots.end() ? static_cast<int32_t>(it->second) : -1;
    }

    uint32_t ComponentPool::Add(ActorID actor, uint64_t version, bool* created, bool active)
    {
        auto it = _slots.find(actor);
        if (it != _slots.end())
        {
            if (created)
                *created = false;
            return it->second;
        }
        const uint32_t slot = Count();
        if (slot == _capacity)
            Reserve(_capacity ? _capacity * 2 : 16);
        std::memset(Data(slot), 0, _stride);
        _owners.push_back(actor);
        _refCounts.push_back(0);
        _versions.push_back(version);
        _touched.push_back(0);
        _slots.emplace(actor, slot);
        Touch(slot);
        if (created)
            *created = true;
        for (const DataPoolListener l : ListenerSnapshot())
        {
            if (l.Added)
                l.Added(l.User, actor, slot);
        }
        if (!_partitioned || !active)
            return slot;
        const uint32_t to = _activeCount++;
        Swap(slot, to);
        return to;
    }

    void ComponentPool::RemoveAt(uint32_t slot)
    {
        if (slot >= Count())
            return;
        if (_partitioned && slot < _activeCount)
        {
            Swap(slot, _activeCount - 1);
            slot = --_activeCount;
        }
        const ActorID actor = _owners[slot];
        for (const DataPoolListener l : ListenerSnapshot())
        {
            if (l.Removed)
                l.Removed(l.User, actor, slot);
        }
        const uint32_t last = Count() - 1;
        _slots.erase(actor);
        if (slot != last)
        {
            std::memcpy(Data(slot), Data(last), _stride);
            const ActorID moved = _owners[last];
            _owners[slot] = moved;
            _refCounts[slot] = _refCounts[last];
            _versions[slot] = _versions[last];
            _touched[slot] = _touched[last];
            _slots[moved] = slot;
            _owners.pop_back();
            _refCounts.pop_back();
            _versions.pop_back();
            _touched.pop_back();
            for (const DataPoolListener l : ListenerSnapshot())
            {
                if (l.Moved)
                    l.Moved(l.User, moved, last, slot);
            }
            return;
        }
        _owners.pop_back();
        _refCounts.pop_back();
        _versions.pop_back();
        _touched.pop_back();
    }

    void ComponentPool::Clear()
    {
        while (Count() > 0)
            RemoveAt(Count() - 1);
        _activeCount = 0;
    }

    bool ComponentPool::SetActive(ActorID actor, bool active)
    {
        if (!_partitioned)
            return false;
        const int32_t found = Find(actor);
        if (found < 0)
            return false;
        const uint32_t slot = static_cast<uint32_t>(found);
        if (active && slot >= _activeCount)
        {
            Swap(slot, _activeCount++);
            Touch(_activeCount - 1);
            return true;
        }
        if (!active && slot < _activeCount)
        {
            Swap(slot, --_activeCount);
            Touch(_activeCount);
            return true;
        }
        return false;
    }

    void ComponentPool::Swap(uint32_t a, uint32_t b)
    {
        if (a == b)
            return;
        if (_scratch.size() < _stride)
            _scratch.resize(_stride);
        std::memcpy(_scratch.data(), Data(a), _stride);
        std::memcpy(Data(a), Data(b), _stride);
        std::memcpy(Data(b), _scratch.data(), _stride);
        std::swap(_owners[a], _owners[b]);
        std::swap(_refCounts[a], _refCounts[b]);
        std::swap(_versions[a], _versions[b]);
        std::swap(_touched[a], _touched[b]);
        _slots[_owners[a]] = a;
        _slots[_owners[b]] = b;
        const uint32_t scratch = Count();
        for (const DataPoolListener l : ListenerSnapshot())
        {
            if (l.Swapped)
            {
                l.Swapped(l.User, a, b);
                continue;
            }
            if (!l.Moved)
                continue;
            l.Moved(l.User, _owners[b], a, scratch);
            l.Moved(l.User, _owners[a], b, a);
            l.Moved(l.User, _owners[b], scratch, b);
        }
    }

    void ComponentPool::StampAll(uint64_t version)
    {
        std::fill(_versions.begin(), _versions.end(), version);
        TouchAll();
    }

    void ComponentPool::Touch(uint32_t slot)
    {
        if (!_tracking)
            return;
        std::atomic_ref<uint8_t>(_touched[slot]).store(1, std::memory_order_relaxed);
        _anyTouched.store(true, std::memory_order_release);
    }

    void ComponentPool::TouchAll()
    {
        if (!_tracking || _touched.empty())
            return;
        std::memset(_touched.data(), 1, _touched.size());
        _anyTouched.store(true, std::memory_order_release);
    }

    uint32_t ComponentPool::TakeTouched(uint32_t* outSlots, uint32_t capacity)
    {
        if (!outSlots)
            return 0;
        if (!_tracking)
        {
            _tracking = true;
            TouchAll();
        }
        if (!_anyTouched.exchange(false, std::memory_order_acquire))
            return 0;
        uint32_t taken = 0;
        const uint8_t* begin = _touched.data();
        const uint8_t* end = begin + _touched.size();
        for (const uint8_t* at = begin; at < end; ++at)
        {
            at = static_cast<const uint8_t*>(std::memchr(at, 1, static_cast<size_t>(end - at)));
            if (!at)
                break;
            if (taken == capacity)
            {
                _anyTouched.store(true, std::memory_order_release);
                break;
            }
            const uint32_t slot = static_cast<uint32_t>(at - begin);
            _touched[slot] = 0;
            outSlots[taken++] = slot;
        }
        return taken;
    }

    void ComponentPool::AddListener(const DataPoolListener& listener)
    {
        RemoveListener(listener);
        _listeners.push_back(listener);
    }

    void ComponentPool::RemoveListener(const DataPoolListener& listener)
    {
        std::erase_if(_listeners, [&](const DataPoolListener& l)
            {
                return l.Added == listener.Added && l.Removed == listener.Removed && l.Moved == listener.Moved && l.Swapped == listener.Swapped && l.User == listener.User;
            });
    }

    void ComponentPool::Reserve(uint32_t capacity)
    {
        if (capacity <= _capacity)
            return;
        auto* data = static_cast<uint8_t*>(::operator new(static_cast<size_t>(capacity) * _stride, std::align_val_t(_align)));
        if (_data)
        {
            std::memcpy(data, _data, static_cast<size_t>(Count()) * _stride);
            ::operator delete(_data, std::align_val_t(_align));
        }
        _data = data;
        _capacity = capacity;
    }

    void ComponentPool::MoveListenersTo(ComponentPool& other)
    {
        for (const DataPoolListener& l : _listeners)
            other.AddListener(l);
        _listeners.clear();
    }

    uint32_t ComponentPool::AppendRaw(ActorID actor, uint32_t refCount, uint64_t version)
    {
        const uint32_t slot = Count();
        if (slot == _capacity)
            Reserve(_capacity ? _capacity * 2 : 16);
        std::memset(Data(slot), 0, _stride);
        _owners.push_back(actor);
        _refCounts.push_back(refCount);
        _versions.push_back(version);
        _touched.push_back(0);
        _slots.emplace(actor, slot);
        Touch(slot);
        return slot;
    }
}
