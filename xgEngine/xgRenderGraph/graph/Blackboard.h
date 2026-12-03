// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// A typed bag of per-frame or per-view data that features share without knowing each other: one entry per type,
// created by the feature that produces it and read by the ones after it (ViewResources: Color, Depth).
#pragma once
#include <cstdint>
#include <memory>
#include <vector>

namespace xg::rg {

    class Blackboard
    {
    public:
        template <typename T>
        T& Add()
        {
            if (T* existing = Find<T>())
            {
                *existing = T();
                return *existing;
            }
            auto entry = std::make_unique<Entry<T>>();
            T& value = entry->Value;
            _entries.push_back({ Key<T>(), std::move(entry) });
            return value;
        }

        template <typename T>
        T* Find()
        {
            for (auto& entry : _entries)
                if (entry.Type == Key<T>())
                    return &static_cast<Entry<T>*>(entry.Value.get())->Value;
            return nullptr;
        }

        template <typename T>
        const T* Find() const
        {
            return const_cast<Blackboard*>(this)->Find<T>();
        }

        template <typename T>
        T& Get()
        {
            if (T* value = Find<T>())
                return *value;
            return Add<T>();
        }

        void Clear() { _entries.clear(); }

    private:
        struct EntryBase { virtual ~EntryBase() = default; };
        template <typename T> struct Entry final : EntryBase { T Value{}; };
        struct Slot
        {
            uintptr_t Type;
            std::unique_ptr<EntryBase> Value;
        };

        template <typename T>
        static uintptr_t Key()
        {
            static const char _key = 0;
            return reinterpret_cast<uintptr_t>(&_key);
        }

        std::vector<Slot> _entries;
    };

}
