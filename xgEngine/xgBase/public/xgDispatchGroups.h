// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <memory>
#include <string>
#include <vector>
#include "xgDispatch.h"
#include "xgJSON.h"

namespace xg
{
    // Owns the texts of a list of groups, for DispatchGraph::SetGroups.
    class DispatchGroupList
    {
    public:
        void Add(const DispatchGroupDesc& group)
        {
            Entry entry;
            entry.Name = group.Name ? group.Name : "";
            for (uint32_t i = 0; i < group.AfterCount && group.After; ++i)
                if (group.After[i])
                    entry.After.emplace_back(group.After[i]);
            entry.Flow = group.Flow;
            entry.Flags = group.Flags;
            _entries.push_back(std::move(entry));
        }

        // "BeforePhysics" and "AfterPhysics", each a list of { "Name", "After", "Parallel", "Enabled" }.
        void Read(const JSON& table)
        {
            for (const DispatchFlow flow : { DispatchFlow::BeforePhysics, DispatchFlow::AfterPhysics })
            {
                const char* key = flow == DispatchFlow::BeforePhysics ? "BeforePhysics" : "AfterPhysics";
                for (int i = 0; i < table.GetArraySize(key); ++i)
                {
                    JSON group;
                    if (!table.GetArrayItem(key, i, group))
                        continue;
                    Entry entry;
                    entry.Name = group.GetString("Name", "");
                    for (int a = 0; a < group.GetArraySize("After"); ++a)
                        if (const char* name = group.GetArrayString("After", a, nullptr))
                            entry.After.emplace_back(name);
                    entry.Flow = flow;
                    entry.Flags = (group.GetBool("Parallel") ? static_cast<uint32_t>(DispatchGroupFlags::Parallel) : 0u)
                        | (group.GetBool("Enabled", true) ? 0u : static_cast<uint32_t>(DispatchGroupFlags::Off));
                    _entries.push_back(std::move(entry));
                }
            }
        }

        // Valid until the list changes or moves.
        const std::vector<DispatchGroupDesc>& Descs()
        {
            _after.assign(_entries.size(), {});
            _descs.clear();
            for (size_t i = 0; i < _entries.size(); ++i)
            {
                const Entry& entry = _entries[i];
                for (const std::string& name : entry.After)
                    _after[i].push_back(name.c_str());
                _descs.push_back({ entry.Name.c_str(), _after[i].data(), static_cast<uint32_t>(_after[i].size()), entry.Flow, entry.Flags, 0u });
            }
            return _descs;
        }

    private:
        struct Entry
        {
            std::string Name;
            std::vector<std::string> After;
            DispatchFlow Flow = DispatchFlow::BeforePhysics;
            uint32_t Flags = 0;
        };

        std::vector<Entry> _entries;
        std::vector<std::vector<const char*>> _after;
        std::vector<DispatchGroupDesc> _descs;
    };
}
