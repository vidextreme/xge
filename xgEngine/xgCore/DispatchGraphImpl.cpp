// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "DispatchGraphImpl.h"
#include <algorithm>
#include <cstring>
#include <unordered_set>
#include "DispatchGuard.h"
#include "xgChunkFile.h"
#include "xgStream.h"
#include "ScriptTree.h"
#include "xgFrameTimings.h"
#include "xgScriptEngine.h"
#include "xgScriptModule.h"

namespace xg
{
    namespace
    {
        constexpr uint32_t NoGroup = ~0u;
        constexpr uint32_t TagGroups = MakeChunkTag('D', 'G', 'G', 'R');
        constexpr size_t OutboxBudget = 16u * 1024u * 1024u;

        thread_local bool _inBatch = false;
        thread_local bool _preparing = false;
        thread_local void* _runningBatch = nullptr;
        DispatchGraphImpl* _activeGraph = nullptr;

        // Group names keep their address for good, so callers may compare pointers.
        const char* Intern(const std::string& name)
        {
            static std::unordered_set<std::string> _names;
            return _names.insert(name).first->c_str();
        }

        FrameTimeKind TimeKindOf(DispatchStepKind kind)
        {
            switch (kind)
            {
            case DispatchStepKind::Update: return FrameTimeKind::Update;
            case DispatchStepKind::FixedUpdate: return FrameTimeKind::FixedUpdate;
            case DispatchStepKind::DataUpdate: return FrameTimeKind::DataUpdate;
            default: return FrameTimeKind::System;
            }
        }

        bool Overlaps(const std::vector<DataTypeID>& a, const std::vector<DataTypeID>& b)
        {
            for (const DataTypeID id : a)
                if (id != 0 && std::find(b.begin(), b.end(), id) != b.end())
                    return true;
            return false;
        }

        bool Same(const ResourceGUID& a, const ResourceGUID& b)
        {
            return a.Hi == b.Hi && a.Lo == b.Lo;
        }

        bool Wins(const DispatchSceneGraph& a, const DispatchSceneGraph& b)
        {
            if ((a.Retain != 0) != (b.Retain != 0))
                return a.Retain == 0;
            if (a.Priority != b.Priority)
                return a.Priority > b.Priority;
            return a.Retain != 0 ? a.Scene < b.Scene : a.Scene > b.Scene;
        }

        void WriteError(const std::string& text, char* error, uint32_t errorSize)
        {
            if (!error || errorSize == 0)
                return;
            const size_t length = (std::min)(text.size(), static_cast<size_t>(errorSize - 1));
            std::memcpy(error, text.data(), length);
            error[length] = '\0';
        }

        class Preparing
        {
        public:
            Preparing() : _before(_preparing) { _preparing = true; }
            ~Preparing() { _preparing = _before; }

        private:
            bool _before;
        };
    }

    std::atomic<int32_t> DispatchGuard::_inFlight = 0;

    std::atomic<int32_t> DispatchGuard::_dataInFlight = 0;

    void DispatchGuard::Wait(bool dataOnly)
    {
        if (_preparing || !_activeGraph)
            return;
        if (dataOnly)
            _activeGraph->SyncData(0);
        else
            _activeGraph->Sync();
    }

    DispatchGraphImpl::DispatchGraphImpl(ScriptEngine* engine, ComponentDataRegistry* data, JobSystem* jobs, ScriptTree* tree)
        : _engine(engine), _data(data), _jobs(jobs), _tree(tree), _mainThread(std::this_thread::get_id())
    {
        SetGroups(nullptr, 0, nullptr, 0);
    }

    DispatchGraphImpl::~DispatchGraphImpl()
    {
        Shutdown();
    }

    void DispatchGraphImpl::Shutdown()
    {
        Sync();
        if (_activeGraph == this)
            _activeGraph = nullptr;
        if (_onShutdown)
            _onShutdown();
        _onShutdown = nullptr;
        _steps.clear();
        _modules.clear();
        for (std::vector<Message>& inbox : _inbox)
            inbox.clear();
        _dirty = true;
    }

    // ------------------------------------------------------------
    // Groups
    // ------------------------------------------------------------
    bool DispatchGraphImpl::SetGroups(const DispatchGroupDesc* groups, uint32_t count, char* error, uint32_t errorSize)
    {
        std::vector<Group> sorted;
        std::string problem;
        if (_running)
            problem = "The groups can't change while the frame's functions run";
        const bool ok = !_running && Sort(groups, count, sorted, problem);
        WriteError(problem, error, errorSize);
        if (!ok)
            return false;
        _use.Graph = {};
        _use.Scene = 0;
        _useName.clear();
        UseGroups(std::move(sorted));
        return true;
    }

    bool DispatchGraphImpl::Sort(const DispatchGroupDesc* groups, uint32_t count, std::vector<Group>& sorted, std::string& error)
    {
        const auto fail = [&](const std::string& text)
            {
                error = text;
                return false;
            };

        std::vector<Group> next;
        for (uint32_t i = 0; i < count && groups; ++i)
        {
            Group group;
            group.Name = groups[i].Name ? groups[i].Name : "";
            group.Flow = groups[i].Flow == DispatchFlow::AfterPhysics ? DispatchFlow::AfterPhysics : DispatchFlow::BeforePhysics;
            group.Flags = groups[i].Flags;
            for (uint32_t a = 0; a < groups[i].AfterCount && groups[i].After; ++a)
                if (groups[i].After[a])
                    group.AfterNames.emplace_back(groups[i].After[a]);
            if (group.Name.empty())
                return fail("A group has no name");
            for (const Group& other : next)
                if (other.Name == group.Name)
                    return fail("Two groups are named " + group.Name);
            if (group.Name == DefaultGroup)
            {
                if (group.Flow != DispatchFlow::BeforePhysics)
                    return fail("Default belongs to the Before Physics flow");
                group.Flags = 0;
            }
            next.push_back(std::move(group));
        }
        if (std::none_of(next.begin(), next.end(), [](const Group& g) { return g.Name == DefaultGroup; }))
        {
            Group standard;
            standard.Name = DefaultGroup;
            next.insert(next.begin(), std::move(standard));
        }

        const size_t total = next.size();
        std::vector<std::vector<size_t>> after(total);
        for (size_t i = 0; i < total; ++i)
        {
            for (const std::string& name : next[i].AfterNames)
            {
                const auto found = std::find_if(next.begin(), next.end(), [&](const Group& g) { return g.Name == name; });
                if (found == next.end())
                    return fail(next[i].Name + " runs after " + name + ", which doesn't exist");
                if (found->Flow != next[i].Flow)
                    return fail(next[i].Name + " and " + name + " are in different flows");
                after[i].push_back(static_cast<size_t>(found - next.begin()));
            }
        }
        std::vector<size_t> order;
        std::vector<bool> placed(total, false);
        for (const DispatchFlow flow : { DispatchFlow::BeforePhysics, DispatchFlow::AfterPhysics })
        {
            for (bool found = true; found;)
            {
                found = false;
                for (size_t i = 0; i < total && !found; ++i)
                {
                    if (placed[i] || next[i].Flow != flow || std::any_of(after[i].begin(), after[i].end(), [&](size_t a) { return !placed[a]; }))
                        continue;
                    placed[i] = true;
                    order.push_back(i);
                    found = true;
                }
            }
        }
        if (order.size() != total)
        {
            size_t at = static_cast<size_t>(std::find(placed.begin(), placed.end(), false) - placed.begin());
            std::vector<size_t> path;
            while (std::find(path.begin(), path.end(), at) == path.end())
            {
                path.push_back(at);
                at = *std::find_if(after[at].begin(), after[at].end(), [&](size_t a) { return !placed[a]; });
            }
            std::string circle = next[at].Name;
            for (auto it = path.rbegin(); it != path.rend(); ++it)
            {
                circle += " > " + next[*it].Name;
                if (*it == at)
                    break;
            }
            return fail("The links go in a circle: " + circle);
        }

        sorted.clear();
        std::vector<size_t> position(total);
        for (size_t i = 0; i < total; ++i)
            position[order[i]] = i;
        for (const size_t i : order)
        {
            Group group = next[i];
            group.Label = Intern(group.Name);
            group.Before.assign(total, 0);
            for (const size_t a : after[i])
            {
                group.Before[position[a]] = 1;
                for (size_t b = 0; b < total; ++b)
                    group.Before[b] |= sorted[position[a]].Before[b];
            }
            sorted.push_back(std::move(group));
        }
        return true;
    }

    void DispatchGraphImpl::UseGroups(std::vector<Group> sorted)
    {
        std::vector<std::vector<Message>> inbox(sorted.size());
        for (size_t g = 0; g < _inbox.size(); ++g)
        {
            const auto found = std::find_if(sorted.begin(), sorted.end(), [&](const Group& s) { return s.Name == _groups[g].Name; });
            const size_t target = found == sorted.end() ? static_cast<size_t>(std::find_if(sorted.begin(), sorted.end(), [](const Group& s) { return s.Name == DefaultGroup; }) - sorted.begin())
                                                        : static_cast<size_t>(found - sorted.begin());
            for (Message& message : _inbox[g])
            {
                message.SenderGroup = 0;
                inbox[target].push_back(std::move(message));
            }
        }
        _inbox = std::move(inbox);
        _groups = std::move(sorted);
        _currentGroup = GroupOf(DefaultGroup);
        ++_revision;
        _dirty = true;
    }

    // ------------------------------------------------------------
    // Graph assets
    // ------------------------------------------------------------
    void DispatchGraphImpl::SetProjectGraph(const ResourceGUID* graph)
    {
        _projectGraph = graph ? *graph : ResourceGUID{};
        _choose = true;
    }

    void DispatchGraphImpl::SetSceneGraphs(uint32_t moduleId, const DispatchSceneGraph* scenes, uint32_t count)
    {
        std::erase_if(_sceneGraphs, [&](const SceneGraph& s) { return s.ModuleId == moduleId; });
        for (uint32_t i = 0; i < count && scenes; ++i)
            AddSceneGraph(moduleId, &scenes[i]);
        _choose = true;
    }

    void DispatchGraphImpl::AddSceneGraph(uint32_t moduleId, const DispatchSceneGraph* scene)
    {
        if (!scene || IsZero(scene->Graph))
            return;
        _sceneGraphs.push_back({ moduleId, *scene });
        _choose = true;
    }

    void DispatchGraphImpl::RemoveSceneGraph(uint32_t moduleId, uint32_t scene)
    {
        if (std::erase_if(_sceneGraphs, [&](const SceneGraph& s) { return s.ModuleId == moduleId && s.Asks.Scene == scene; }) > 0)
            _choose = true;
    }

    bool DispatchGraphImpl::SetGraphDraft(const ResourceGUID* graph, const char* name, const DispatchGroupDesc* groups, uint32_t count, char* error, uint32_t errorSize)
    {
        if (!graph || IsZero(*graph))
        {
            WriteError("There is no graph", error, errorSize);
            return false;
        }
        std::vector<Group> sorted;
        std::string problem;
        const bool ok = Sort(groups, count, sorted, problem);
        WriteError(problem, error, errorSize);
        GraphDraft draft;
        draft.Graph = *graph;
        draft.Name = name ? name : "";
        for (uint32_t i = 0; ok && i < count && groups; ++i)
            draft.Groups.Add(groups[i]);
        std::erase_if(_drafts, [&](const GraphDraft& d) { return Same(d.Graph, *graph); });
        _drafts.push_back(std::move(draft));
        if (Same(_chosen, *graph))
            _choose = _readAgain = true;
        return ok;
    }

    void DispatchGraphImpl::DropGraphDraft(const ResourceGUID* graph)
    {
        if (graph && std::erase_if(_drafts, [&](const GraphDraft& d) { return Same(d.Graph, *graph); }) > 0 && Same(_chosen, *graph))
            _choose = _readAgain = true;
    }

    void DispatchGraphImpl::GetGraphInUse(DispatchGraphUse* use) const
    {
        if (!use)
            return;
        *use = _use;
        use->Name = Intern(_useName);
    }

    std::string DispatchGraphImpl::GraphLabel() const
    {
        return _useName.empty() ? "the Dispatch Graph" : _useName;
    }

    bool DispatchGraphImpl::ReadGraph(const ResourceGUID& graph, std::string& name, DispatchGroupList& groups) const
    {
        ResourceSystem* resources = _engine ? _engine->GetSubsystem<ResourceSystem>() : nullptr;
        ResourceBlob blob = {};
        if (!resources || !resources->ReadFile(&graph, "xdx", &blob))
            return false;
        const auto* data = static_cast<const uint8_t*>(blob.Data);
        bool found = false;
        uint64_t cursor = sizeof(ChunkFileHeader);
        while (ValidateChunkFile(data, blob.Size) == ChunkFileStatus::Valid && !found && cursor < blob.Size)
        {
            ChunkView item;
            if (!chunkfile::ReadChunk(data, blob.Size, cursor, item))
                break;
            uint64_t inner = item.Offset + sizeof(ResourceGUID);
            while (item.Type == ChunkTagItem && !found && inner < item.Offset + item.Size)
            {
                ChunkView chunk;
                if (!chunkfile::ReadChunk(data, item.Offset + item.Size, inner, chunk))
                    break;
                if (chunk.Type != TagGroups)
                    continue;
                std::string text(reinterpret_cast<const char*>(data + chunk.Offset), static_cast<size_t>(chunk.Size));
                MemoryStreamUnique stream = CreateMemoryStream(text.data(), text.size());
                JSON table;
                if (!stream || !table.Load(*stream))
                    break;
                name = table.GetString("Name", "");
                groups.Read(table);
                found = true;
            }
        }
        resources->FreeBlob(&blob);
        return found;
    }

    void DispatchGraphImpl::ChooseGraph()
    {
        if (!_choose)
            return;
        _choose = false;
        const DispatchSceneGraph* scene = nullptr;
        for (const SceneGraph& entry : _sceneGraphs)
            if (!scene || Wins(entry.Asks, *scene))
                scene = &entry.Asks;
        const ResourceGUID graph = scene ? scene->Graph : _projectGraph;
        const bool switched = !Same(graph, _chosen);
        if (!switched && !_readAgain)
        {
            if (Same(_use.Graph, graph))
                _use.Scene = scene ? scene->Scene : 0;
            return;
        }
        _readAgain = false;
        _chosen = graph;
        _useName.clear();
        std::vector<Group> sorted;
        std::string error;
        DispatchGroupList file;
        DispatchGroupList* groups = nullptr;
        if (!IsZero(graph))
        {
            const auto draft = std::find_if(_drafts.begin(), _drafts.end(), [&](const GraphDraft& d) { return Same(d.Graph, graph); });
            if (draft != _drafts.end())
            {
                _useName = draft->Name;
                groups = &draft->Groups;
            }
            else if (ReadGraph(graph, _useName, file))
                groups = &file;
            else
                error = "there is no built data for it";
        }
        if (groups)
        {
            const std::vector<DispatchGroupDesc>& descs = groups->Descs();
            Sort(descs.data(), static_cast<uint32_t>(descs.size()), sorted, error);
        }
        if (!error.empty())
        {
            char text[ResourceIDTextCapacity] = {};
            const ResourceID id = { graph, {} };
            FormatResourceID(&id, text, ResourceIDTextCapacity);
            xg::Log(MessageType::Error, "[Dispatch] The graph %s can't be used, so every function runs in Default: %s", _useName.empty() ? text : _useName.c_str(), error.c_str());
        }
        if (!groups || !error.empty())
            Sort(nullptr, 0, sorted, error);
        _use.Graph = graph;
        _use.Scene = scene ? scene->Scene : 0;
        UseGroups(std::move(sorted));
        if (!switched)
            return;
        ++_use.Switches;
        _races.clear();
        _raceChecked.clear();
        for (const std::unique_ptr<Step>& step : _steps)
            step->FrameMs = step->LastMs = step->AverageMs = 0.0;
        if (IsZero(graph))
            xg::Log(MessageType::Info, "[Dispatch] No graph in use: every function runs in Default");
        else
            xg::Log(MessageType::Info, "[Dispatch] Graph in use: %s, %u group(s) (%s)", GraphLabel().c_str(), GetGroupCount(), scene ? "from a scene" : "project default");
    }

    uint32_t DispatchGraphImpl::GroupOf(const std::string& name) const
    {
        for (uint32_t i = 0; i < _groups.size(); ++i)
            if (_groups[i].Name == name)
                return i;
        return NoGroup;
    }

    uint32_t DispatchGraphImpl::GroupOfModule(const ScriptModule* module) const
    {
        const ScriptNode* node = module && _tree ? _tree->FindNodeById(module->GetModuleId()) : nullptr;
        const uint32_t group = node && !node->GetDispatchGroup().empty() ? GroupOf(node->GetDispatchGroup()) : NoGroup;
        return group == NoGroup ? GroupOf(DefaultGroup) : group;
    }

    uint32_t DispatchGraphImpl::GetGroupCount()
    {
        return static_cast<uint32_t>(_groups.size());
    }

    bool DispatchGraphImpl::GetGroup(uint32_t index, DispatchGroupInfo* info)
    {
        if (!info || index >= _groups.size())
            return false;
        if (_dirty && !_running)
            Rebuild();
        const Group& group = _groups[index];
        const auto steps = std::count_if(_steps.begin(), _steps.end(), [&](const std::unique_ptr<Step>& s) { return s->Alive && s->Group == index; });
        *info = { group.Label, group.Flow, group.Flags, static_cast<uint32_t>(steps), 0u };
        return true;
    }

    // ------------------------------------------------------------
    // Steps
    // ------------------------------------------------------------
    uint32_t DispatchGraphImpl::AddStep(uint32_t moduleId, const DispatchStepDesc* desc)
    {
        if (!desc || !desc->Name || !*desc->Name || !desc->Function || (desc->ReadCount > 0 && !desc->Reads) || (desc->WriteCount > 0 && !desc->Writes))
        {
            xg::Log(MessageType::Error, "[Dispatch] A step needs a name and a function");
            return 0;
        }
        const bool splits = (desc->Flags & static_cast<uint32_t>(DispatchStepFlags::Splits)) != 0;
        if ((splits && !desc->Prepare) || (desc->Thread == DispatchThread::Worker && !desc->Prepare && desc->WriteCount == 0))
        {
            xg::Log(MessageType::Error, "[Dispatch] %s: a worker step needs a data type to write, or Prepare", desc->Name);
            return 0;
        }
        if (desc->Thread == DispatchThread::Worker && (desc->Flags & static_cast<uint32_t>(DispatchStepFlags::Fixed)) != 0)
        {
            xg::Log(MessageType::Error, "[Dispatch] %s: a fixed step runs on the main thread", desc->Name);
            return 0;
        }
        auto step = std::make_unique<Step>();
        step->Id = ++_nextId;
        step->ModuleId = moduleId;
        step->Name = desc->Name;
        step->Wanted = desc->Group && *desc->Group ? desc->Group : DefaultGroup;
        step->Desc = *desc;
        step->Reads.assign(desc->Reads, desc->Reads + desc->ReadCount);
        step->Writes.assign(desc->Writes, desc->Writes + desc->WriteCount);
        step->Desc.Name = nullptr;
        step->Desc.Group = nullptr;
        step->Desc.Reads = nullptr;
        step->Desc.Writes = nullptr;
        _steps.push_back(std::move(step));
        _dirty = true;
        return _nextId;
    }

    void DispatchGraphImpl::RemoveStep(uint32_t id)
    {
        for (const std::unique_ptr<Step>& step : _steps)
        {
            if (step->Id != id || !step->Alive)
                continue;
            Sync();
            step->Alive = false;
            _dirty = true;
        }
        DropDead();
    }

    void DispatchGraphImpl::RemoveSteps(uint32_t moduleId)
    {
        SetSceneGraphs(moduleId, nullptr, 0);
        const auto isOf = [moduleId](const Race& race) { return race.ModuleId == moduleId; };
        std::erase_if(_races, isOf);
        std::erase_if(_raceChecked, isOf);
        Sync();
        for (const std::unique_ptr<Step>& step : _steps)
            if (step->ModuleId == moduleId)
                step->Alive = false;
        for (ModuleEntry& entry : _modules)
            if (entry.ModuleId == moduleId)
                entry.Desc = {};
        std::erase_if(_modules, [&](const ModuleEntry& entry) { return !_running && entry.ModuleId == moduleId; });
        _dirty = true;
        DropDead();
    }

    void DispatchGraphImpl::DropDead()
    {
        if (_running)
            return;
        std::erase_if(_steps, [](const std::unique_ptr<Step>& step) { return !step->Alive; });
        std::erase_if(_modules, [](const ModuleEntry& e) { return !e.Desc.Begin && !e.Desc.End && !e.Desc.GroupBegin; });
    }

    void DispatchGraphImpl::SetModule(uint32_t moduleId, const DispatchModuleDesc* desc)
    {
        if (!desc)
            return;
        _dirty = true;
        for (ModuleEntry& entry : _modules)
        {
            if (entry.ModuleId == moduleId)
            {
                entry.Desc = *desc;
                return;
            }
        }
        _modules.push_back({ moduleId, *desc });
    }

    uint32_t DispatchGraphImpl::GetStepCount()
    {
        return static_cast<uint32_t>(_steps.size());
    }

    bool DispatchGraphImpl::GetStep(uint32_t index, DispatchStepInfo* info)
    {
        if (!info || index >= _steps.size())
            return false;
        if (_dirty && !_running)
            Rebuild();
        if (index >= _steps.size() || !_steps[index]->Alive)
            return false;
        const Step& step = *_steps[index];
        *info = { step.Name.c_str(), _groups[step.Group].Label, Intern(step.Wanted), step.Id, step.ModuleId, step.Desc.Kind, step.Desc.Flags,
            step.OnWorkers ? 1u : 0u, step.Count, step.LastMs, step.AverageMs };
        return true;
    }

    // ------------------------------------------------------------
    // The plan
    // ------------------------------------------------------------
    void DispatchGraphImpl::Rebuild()
    {
        DropDead();
        const uint32_t standard = GroupOf(DefaultGroup);
        for (const std::unique_ptr<Step>& step : _steps)
        {
            const uint32_t group = GroupOf(step->Wanted);
            step->GroupMissing = group == NoGroup;
            step->Group = group == NoGroup ? standard : group;
            const std::string report = step->Name + "|" + step->Wanted + "|" + GraphLabel();
            if (!step->GroupMissing)
                _reported.erase(report);
            else if (_reported.emplace(report, true).second)
                xg::Log(MessageType::Warning, "[Dispatch] %s asks for the group %s, which %s doesn't have: it runs in Default", step->Name.c_str(), step->Wanted.c_str(), GraphLabel().c_str());
            step->OnWorkers = step->Desc.Thread == DispatchThread::Worker
                || ((step->Desc.Flags & static_cast<uint32_t>(DispatchStepFlags::Splits)) != 0 && (_groups[step->Group].Flags & static_cast<uint32_t>(DispatchGroupFlags::Parallel)) != 0);
        }
        _fixed.clear();
        for (const std::unique_ptr<Step>& step : _steps)
            if ((step->Desc.Flags & static_cast<uint32_t>(DispatchStepFlags::Fixed)) != 0)
                _fixed.push_back(step.get());
        std::stable_sort(_fixed.begin(), _fixed.end(), [](const Step* a, const Step* b)
            {
                if (a->Group != b->Group)
                    return a->Group < b->Group;
                if (a->ModuleId != b->ModuleId)
                    return a->ModuleId < b->ModuleId;
                return a->Desc.Phase < b->Desc.Phase;
            });
        BuildPlan(DispatchFlow::BeforePhysics);
        BuildPlan(DispatchFlow::AfterPhysics);
        _dirty = false;
    }

    bool DispatchGraphImpl::Conflicts(const Step& a, const Step& b) const
    {
        return (a.Desc.Owner != 0 && a.Desc.Owner == b.Desc.Owner && a.ModuleId == b.ModuleId)
            || Overlaps(a.Writes, b.Writes) || Overlaps(a.Writes, b.Reads) || Overlaps(a.Reads, b.Writes);
    }

    bool DispatchGraphImpl::DependsOn(const Item& later, const Item& earlier) const
    {
        const auto isData = [](const Step* step) { return step && step->Desc.Thread == DispatchThread::Worker; };
        if (later.Group == earlier.Group)
            return !(isData(later.Target) && isData(earlier.Target) && _groups[later.Group].Name != DefaultGroup && !Conflicts(*later.Target, *earlier.Target));
        if (_groups[later.Group].Before[earlier.Group])
            return true;
        if (later.Kind == ItemKind::ModuleEnd || earlier.Kind == ItemKind::ModuleBegin)
            return later.ModuleId == earlier.ModuleId;
        if (!later.Target || !earlier.Target)
            return false;
        if (later.Target->OnWorkers && earlier.Target->OnWorkers && (UsesAnyData(*later.Target) || UsesAnyData(*earlier.Target)))
            return true;
        return Conflicts(*later.Target, *earlier.Target);
    }

    void DispatchGraphImpl::BuildPlan(DispatchFlow flow)
    {
        Plan& plan = _plans[static_cast<uint32_t>(flow)];
        plan = {};
        std::vector<uint32_t> groups;
        for (uint32_t g = 0; g < _groups.size(); ++g)
            if (_groups[g].Flow == flow)
                groups.push_back(g);

        std::vector<ModuleEntry> modules = _modules;
        std::stable_sort(modules.begin(), modules.end(), [](const ModuleEntry& a, const ModuleEntry& b) { return a.ModuleId < b.ModuleId; });
        std::vector<ScriptNode*> updated;
        if (_tree)
        {
            _tree->ForEachModule([&](ScriptModule* module)
                {
                    ScriptNode* node = module ? _tree->FindNode(module) : nullptr;
                    if (node && !node->GetDispatchGroup().empty() && GroupOf(node->GetDispatchGroup()) != NoGroup)
                        updated.push_back(node);
                    if (node && flow == DispatchFlow::BeforePhysics)
                        node->SetDispatched(!node->GetDispatchGroup().empty() && GroupOf(node->GetDispatchGroup()) != NoGroup);
                });
        }

        for (const uint32_t g : groups)
        {
            const bool off = (_groups[g].Flags & static_cast<uint32_t>(DispatchGroupFlags::Off)) != 0;
            if (!off)
                plan.Items.push_back({ ItemKind::GroupBegin, g, 0, nullptr, nullptr });
            for (ScriptNode* node : updated)
                if (!off && GroupOf(node->GetDispatchGroup()) == g)
                    plan.Items.push_back({ ItemKind::ModuleUpdate, g, node->GetModule()->GetModuleId(), nullptr, node });

            std::vector<uint32_t> ids;
            for (const ModuleEntry& entry : modules)
                ids.push_back(entry.ModuleId);
            for (const std::unique_ptr<Step>& step : _steps)
                if (step->Group == g && std::find(ids.begin(), ids.end(), step->ModuleId) == ids.end())
                    ids.push_back(step->ModuleId);
            std::sort(ids.begin(), ids.end());
            for (const uint32_t id : ids)
            {
                const bool hooked = std::any_of(modules.begin(), modules.end(), [&](const ModuleEntry& e) { return e.ModuleId == id; });
                if (hooked && flow == DispatchFlow::BeforePhysics && g == groups.front())
                    plan.Items.push_back({ ItemKind::ModuleBegin, g, id, nullptr, nullptr });
                if (hooked)
                    plan.Items.push_back({ ItemKind::GroupBegin, g, id, nullptr, nullptr });
                std::vector<Step*> steps;
                for (const std::unique_ptr<Step>& step : _steps)
                    if (!off && step->Group == g && step->ModuleId == id && (step->Desc.Flags & static_cast<uint32_t>(DispatchStepFlags::Fixed)) == 0)
                        steps.push_back(step.get());
                std::stable_sort(steps.begin(), steps.end(), [](const Step* a, const Step* b) { return a->Desc.Phase < b->Desc.Phase; });
                for (Step* step : steps)
                    plan.Items.push_back({ ItemKind::Step, g, id, step, nullptr });
                if (hooked && flow == DispatchFlow::BeforePhysics && g == groups.back())
                    plan.Items.push_back({ ItemKind::ModuleEnd, g, id, nullptr, nullptr });
            }
        }

        enum class State : uint8_t { Pending, Flying, Done };
        const uint32_t count = static_cast<uint32_t>(plan.Items.size());
        std::vector<State> states(count, State::Pending);
        std::vector<uint32_t> flying;
        const auto onWorkers = [&](uint32_t i) { return plan.Items[i].Target && plan.Items[i].Target->OnWorkers; };
        const auto join = [&](uint32_t i)
            {
                plan.Ops.push_back({ OpKind::Join, i });
                states[i] = State::Done;
                std::erase(flying, i);
            };
        for (;;)
        {
            for (uint32_t i = 0; i < count; ++i)
            {
                if (states[i] != State::Pending || !onWorkers(i))
                    continue;
                bool ready = true;
                for (uint32_t before = 0; before < i && ready; ++before)
                    ready = states[before] == State::Done || !DependsOn(plan.Items[i], plan.Items[before]);
                if (!ready)
                    continue;
                plan.Ops.push_back({ OpKind::Launch, i });
                states[i] = State::Flying;
                flying.push_back(i);
            }
            uint32_t next = count;
            for (uint32_t i = 0; i < count && next == count; ++i)
                if (states[i] == State::Pending && !onWorkers(i))
                    next = i;
            if (next == count)
            {
                if (flying.empty())
                    break;
                join(flying.front());
                continue;
            }
            uint32_t blocker = count;
            for (uint32_t before = 0; before < next && blocker == count; ++before)
                if (onWorkers(before) && states[before] != State::Done && DependsOn(plan.Items[next], plan.Items[before]))
                    blocker = states[before] == State::Flying ? before : flying.front();
            if (blocker != count)
            {
                join(blocker);
                continue;
            }
            plan.Ops.push_back({ OpKind::Run, next });
            states[next] = State::Done;
        }
    }

    // ------------------------------------------------------------
    // Running
    // ------------------------------------------------------------
    void DispatchGraphImpl::ReadDeltas(float actorDt, ActorDeltaFn delta, void* user)
    {
        _deltas.clear();
        const auto add = [&](uint32_t moduleId)
            {
                if (std::none_of(_deltas.begin(), _deltas.end(), [&](const auto& entry) { return entry.first == moduleId; }))
                    _deltas.emplace_back(moduleId, delta ? delta(user, moduleId, actorDt) : actorDt);
            };
        for (const ModuleEntry& entry : _modules)
            add(entry.ModuleId);
        for (const std::unique_ptr<Step>& step : _steps)
            add(step->ModuleId);
    }

    float DispatchGraphImpl::DeltaOf(uint32_t moduleId) const
    {
        for (const auto& [id, dt] : _deltas)
            if (id == moduleId)
                return dt;
        return -1.0f;
    }

    void DispatchGraphImpl::RunFlow(DispatchFlow flow, float dt, float actorDt, ActorDeltaFn delta, void* user)
    {
        static constexpr double AverageWeight = 0.05;

        if (_running)
            return;
        if (flow == DispatchFlow::BeforePhysics)
            ChooseGraph();
        if (_dirty)
            Rebuild();
        _mainThread = std::this_thread::get_id();
        _activeGraph = this;
        FrameTimings* timings = _engine ? _engine->GetFrameTimings() : nullptr;
        _timing = timings && timings->IsOn();
        _spans = _timing && timings->AreSpansOn() ? timings : nullptr;
        if (flow == DispatchFlow::BeforePhysics)
        {
            ReadDeltas(actorDt, delta, user);
            for (const std::unique_ptr<Step>& step : _steps)
            {
                step->AverageMs = !_timing ? 0.0 : step->AverageMs == 0.0 ? step->FrameMs : step->AverageMs + (step->FrameMs - step->AverageMs) * AverageWeight;
                step->LastMs = step->FrameMs;
                step->FrameMs = 0.0;
            }
        }
        _running = true;
        const Plan& plan = _plans[static_cast<uint32_t>(flow)];
        for (const Op& op : plan.Ops)
        {
            const Item& item = plan.Items[op.Item];
            _currentGroup = item.Group;
            if (item.Target)
            {
                const float stepDt = DeltaOf(item.ModuleId);
                if (!item.Target->Alive || stepDt < 0.0f)
                    continue;
                if (op.Kind == OpKind::Launch)
                    Launch(*item.Target, stepDt);
                else if (op.Kind == OpKind::Join)
                    Join(*item.Target);
                else
                    RunMain(*item.Target, stepDt);
                continue;
            }
            RunItem(item, dt);
        }
        _running = false;
        _currentGroup = GroupOf(DefaultGroup);
        DropDead();
    }

    void DispatchGraphImpl::RunItem(const Item& item, float dt)
    {
        if (item.Kind == ItemKind::ModuleUpdate)
        {
            const int64_t start = FrameTimeNow();
            item.Node->UpdateDispatched(dt);
            const int64_t end = FrameTimeNow();
            FrameTimings* timings = _timing ? _engine->GetFrameTimings() : nullptr;
            if (timings)
            {
                const uint32_t id = timings->Register(FrameTimeKind::System, (std::string(item.Node->GetModule()->GetId()) + ".Update").c_str(), item.ModuleId);
                timings->Add(id, static_cast<double>(end - start) * 1e-6, 0);
                timings->AddSpan(id, start, end);
            }
            return;
        }
        if (item.ModuleId == 0)
        {
            Deliver(item.Group);
            return;
        }
        const float moduleDt = DeltaOf(item.ModuleId);
        if (moduleDt < 0.0f)
            return;
        const auto found = std::find_if(_modules.begin(), _modules.end(), [&](const ModuleEntry& e) { return e.ModuleId == item.ModuleId; });
        if (found == _modules.end())
            return;
        const DispatchModuleDesc desc = found->Desc;
        const Group& group = _groups[item.Group];
        if (item.Kind == ItemKind::ModuleBegin && desc.Begin)
            desc.Begin(desc.User, moduleDt);
        else if (item.Kind == ItemKind::ModuleEnd && desc.End)
            desc.End(desc.User, moduleDt);
        else if (item.Kind == ItemKind::GroupBegin && desc.GroupBegin)
            desc.GroupBegin(desc.User, group.Label, (group.Flags & static_cast<uint32_t>(DispatchGroupFlags::Off)) != 0 ? 0u : 1u);
    }

    void DispatchGraphImpl::RunFixed(float fixedDt, ActorDeltaFn delta, void* user)
    {
        if (_running)
            return;
        if (_dirty)
            Rebuild();
        _activeGraph = this;
        FrameTimings* timings = _engine ? _engine->GetFrameTimings() : nullptr;
        _timing = timings && timings->IsOn();
        _spans = _timing && timings->AreSpansOn() ? timings : nullptr;
        _running = true;
        for (Step* step : _fixed)
        {
            if (!step->Alive || (_groups[step->Group].Flags & static_cast<uint32_t>(DispatchGroupFlags::Off)) != 0
                || (delta && delta(user, step->ModuleId, fixedDt) < 0.0f))
                continue;
            _currentGroup = step->Group;
            RunMain(*step, fixedDt);
        }
        _running = false;
        _currentGroup = GroupOf(DefaultGroup);
        DropDead();
    }

    void DispatchGraphImpl::FetchPools(Step& step)
    {
        step.ReadPools.assign(step.Reads.size(), {});
        step.WritePools.assign(step.Writes.size(), {});
        if (_data)
        {
            for (size_t i = 0; i < step.Writes.size(); ++i)
                step.WritePools[i].Data = _data->GetDenseActive(step.Writes[i], &step.WritePools[i].Owners, &step.WritePools[i].Count);
            for (size_t i = 0; i < step.Reads.size(); ++i)
                step.ReadPools[i].Data = const_cast<void*>(_data->PeekDense(step.Reads[i], &step.ReadPools[i].Owners, &step.ReadPools[i].Count, nullptr));
        }
        step.Context.Reads = step.ReadPools.data();
        step.Context.Writes = step.WritePools.data();
    }

    void DispatchGraphImpl::RunMain(Step& step, float dt)
    {
        step.Start = std::chrono::steady_clock::now();
        step.Context = {};
        step.Context.Dt = dt;
        if (!step.Desc.Prepare && !(step.Reads.empty() && step.Writes.empty()))
        {
            DispatchGuard::Enter();
            FetchPools(step);
            step.Context.End = step.WritePools.empty() ? 0u : step.WritePools[0].Count;
            step.Count = step.Context.End;
        }
        else if (step.Desc.Prepare)
        {
            step.Desc.Prepare(step.Desc.User, &step.Context, &step.Count);
        }
        step.Desc.Function(step.Desc.User, &step.Context);
        if (!step.Desc.Prepare && _data)
            for (const DataTypeID type : step.Writes)
                _data->MarkAllChanged(type);
        if (_timing)
        {
            const int64_t end = FrameTimeNow();
            const int64_t start = std::chrono::duration_cast<std::chrono::nanoseconds>(step.Start.time_since_epoch()).count();
            Record(step, static_cast<double>(end - start) * 1e-6);
            if (_spans)
                _spans->AddSpan(step.TimingId, start, end);
        }
    }

    void DispatchGraphImpl::Launch(Step& step, float dt)
    {
        step.Start = std::chrono::steady_clock::now();
        step.LastEnd = step.Start.time_since_epoch().count();
        step.Context = {};
        step.Context.Dt = dt;
        step.Context.Split = 1;
        step.Count = 0;
        if (_raceCheck)
            Sync();
        if (_spans)
            UseTimingId(step);
        uint32_t batches = 0;
        {
            const Preparing preparing;
            if (step.Desc.Prepare)
            {
                batches = step.Desc.Prepare(step.Desc.User, &step.Context, &step.Count);
            }
            else
            {
                FetchPools(step);
                step.Count = step.WritePools[0].Count;
                const uint32_t size = step.Desc.BatchSize ? step.Desc.BatchSize : (std::max)(step.Count, 1u);
                batches = (step.Count + size - 1) / size;
            }
        }
        if (step.Batches.size() < batches)
            step.Batches.resize(batches);
        for (uint32_t i = 0; i < batches; ++i)
        {
            step.Batches[i].Graph = this;
            step.Batches[i].Owner = &step;
            step.Batches[i].Index = i;
        }
        step.Jobs.clear();
        _flying.push_back(&step);
        if (batches <= 1 || !_jobs)
        {
            for (uint32_t i = 0; i < batches; ++i)
                RunBatch(&step.Batches[i]);
            return;
        }
        DispatchGuard::_inFlight.fetch_add(1, std::memory_order_relaxed);
        if (step.Desc.Thread == DispatchThread::Worker)
            DispatchGuard::_dataInFlight.fetch_add(1, std::memory_order_relaxed);
        for (uint32_t i = 0; i < batches; ++i)
        {
            const JobDesc job = { &RunBatch, &step.Batches[i], nullptr, 0, JobQueue::Frame, step.ModuleId };
            step.Jobs.push_back(_jobs->Schedule(&job));
        }
    }

    void DispatchGraphImpl::RunBatch(void* user)
    {
        auto* batch = static_cast<Step::Batch*>(user);
        Step& step = *batch->Owner;
        FrameTimings* const spans = batch->Graph->_spans;
        const int64_t start = spans ? FrameTimeNow() : 0;
        const bool wasInBatch = _inBatch;
        void* const before = _runningBatch;
        _inBatch = true;
        _runningBatch = batch;
        DispatchContext context = step.Context;
        if (step.Desc.Prepare)
        {
            context.Begin = batch->Index;
            context.End = batch->Index + 1;
        }
        else
        {
            const uint32_t size = step.Desc.BatchSize ? step.Desc.BatchSize : (std::max)(step.Count, 1u);
            context.Begin = batch->Index * size;
            context.End = (std::min)(context.Begin + size, step.Count);
        }
        step.Desc.Function(step.Desc.User, &context);
        _inBatch = wasInBatch;
        _runningBatch = before;
        const int64_t now = std::chrono::steady_clock::now().time_since_epoch().count();
        int64_t last = step.LastEnd.load(std::memory_order_relaxed);
        while (last < now && !step.LastEnd.compare_exchange_weak(last, now, std::memory_order_relaxed)) {}
        if (spans)
            spans->AddSpan(step.TimingId, start, FrameTimeNow());
    }

    void DispatchGraphImpl::WaitFor(Step& step)
    {
        if (step.Jobs.empty())
            return;
        for (const JobHandle job : step.Jobs)
            _jobs->Wait(job);
        step.Jobs.clear();
        DispatchGuard::_inFlight.fetch_sub(1, std::memory_order_relaxed);
        if (step.Desc.Thread == DispatchThread::Worker)
            DispatchGuard::_dataInFlight.fetch_sub(1, std::memory_order_relaxed);
    }

    void DispatchGraphImpl::Sync()
    {
        if (_inBatch || std::this_thread::get_id() != _mainThread)
            return;
        for (Step* step : _flying)
            WaitFor(*step);
    }

    void DispatchGraphImpl::SyncData(DataTypeID type)
    {
        if (_inBatch || std::this_thread::get_id() != _mainThread)
            return;
        const auto uses = [type](const std::vector<DataTypeID>& types) { return std::find(types.begin(), types.end(), type) != types.end(); };
        for (Step* step : _flying)
            if (type == 0 ? step->Desc.Thread == DispatchThread::Worker : uses(step->Reads) || uses(step->Writes) || UsesAnyData(*step))
                WaitFor(*step);
    }

    // A data update in Default may read types it doesn't declare, as before there were groups.
    bool DispatchGraphImpl::UsesAnyData(const Step& step) const
    {
        return step.Desc.Kind == DispatchStepKind::DataUpdate && _groups[step.Group].Name == DefaultGroup;
    }

    void DispatchGraphImpl::Join(Step& step)
    {
        WaitFor(step);
        std::erase(_flying, &step);
        const auto finish = std::chrono::steady_clock::now();
        if (step.Alive && step.Desc.Finish)
            step.Desc.Finish(step.Desc.User, &step.Context);
        else if (!step.Desc.Prepare && _data)
            for (const DataTypeID type : step.Writes)
                _data->MarkAllChanged(type);
        for (Step::Batch& batch : step.Batches)
        {
            for (Message& message : batch.Outbox)
            {
                ScriptModule* receiver = _tree ? _tree->FindModuleById(message.Receiver) : nullptr;
                const uint32_t group = GroupOfModule(receiver);
                if (receiver && group == step.Group)
                {
                    const ScriptMessage direct = { message.TypeName.c_str(), message.Payload.data(), message.PayloadSize, message.SourceID };
                    receiver->OnMessage(direct);
                }
                else if (receiver)
                {
                    _inbox[group].push_back(std::move(message));
                }
            }
            batch.Outbox.clear();
        }
        if (_timing)
        {
            const double work = static_cast<double>(step.LastEnd.load() - step.Start.time_since_epoch().count())
                * 1000.0 * std::chrono::steady_clock::period::num / std::chrono::steady_clock::period::den;
            Record(step, work + std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - finish).count());
        }
    }

    void DispatchGraphImpl::UseTimingId(Step& step)
    {
        if (step.TimingId == 0)
            step.TimingId = _engine->GetFrameTimings()->Register(TimeKindOf(step.Desc.Kind), step.Name.c_str(), step.ModuleId);
    }

    void DispatchGraphImpl::Record(Step& step, double ms)
    {
        FrameTimings* timings = _engine->GetFrameTimings();
        UseTimingId(step);
        timings->Add(step.TimingId, ms, step.Count);
        step.FrameMs += ms;
    }

    const int32_t* DispatchGraphImpl::GetInFlight() const
    {
        static_assert(sizeof(std::atomic<int32_t>) == sizeof(int32_t));
        return reinterpret_cast<const int32_t*>(&DispatchGuard::_inFlight);
    }

    bool DispatchGraphImpl::InWorkerStep() const
    {
        return _inBatch;
    }

    // ------------------------------------------------------------
    // Race Check
    // ------------------------------------------------------------
    void DispatchGraphImpl::SetRaceCheck(bool on)
    {
        if (on && !_raceCheck)
        {
            _races.clear();
            _raceChecked.clear();
        }
        _raceCheck = on;
    }

    void DispatchGraphImpl::AddRace(uint32_t moduleId, const char* function, const char* text)
    {
        if (!function)
            return;
        std::vector<Race>& list = text ? _races : _raceChecked;
        const std::string found = text ? text : "";
        for (const Race& race : list)
            if (race.ModuleId == moduleId && race.Function == function && race.Text == found)
                return;
        list.push_back({ moduleId, function, found });
    }

    bool DispatchGraphImpl::GetRace(uint32_t index, const char** function, const char** text) const
    {
        if (index >= _races.size() || !function || !text)
            return false;
        *function = _races[index].Function.c_str();
        *text = _races[index].Text.c_str();
        return true;
    }

    // ------------------------------------------------------------
    // Messages
    // ------------------------------------------------------------
    bool DispatchGraphImpl::Defer(const ScriptMessage& message, ScriptModule* receiver)
    {
        auto* batch = static_cast<Step::Batch*>(_runningBatch);
        const uint32_t sender = batch ? batch->Owner->Group : _currentGroup;
        const uint32_t group = GroupOfModule(receiver);
        if (!batch && (sender == group || std::this_thread::get_id() != _mainThread))
            return false;
        Message copy;
        copy.TypeName = message.TypeName ? message.TypeName : "";
        const size_t size = message.Payload && message.PayloadSize > 0 ? static_cast<size_t>(message.PayloadSize) : 0;
        copy.Payload.resize(size + 1, '\0');
        if (size > 0)
            std::memcpy(copy.Payload.data(), message.Payload, size);
        copy.PayloadSize = message.PayloadSize;
        copy.SourceID = message.SourceID;
        copy.Receiver = receiver->GetModuleId();
        copy.SenderGroup = sender;
        (batch ? batch->Outbox : _inbox[group]).push_back(std::move(copy));
#ifdef _DEBUG
        if (!batch)
        {
            size_t bytes = 0;
            for (const Message& waiting : _inbox[group])
                bytes += waiting.Payload.size();
            if (bytes > OutboxBudget && _reported.emplace("outbox|" + _groups[group].Name, true).second)
                xg::Log(MessageType::Warning, "[Dispatch] More than %zu MB of messages wait for the group %s", OutboxBudget / (1024u * 1024u), _groups[group].Name.c_str());
        }
#endif
        return true;
    }

    void DispatchGraphImpl::Deliver(uint32_t group)
    {
        if (_inbox[group].empty())
            return;
        std::vector<Message> messages = std::move(_inbox[group]);
        _inbox[group].clear();
        std::stable_sort(messages.begin(), messages.end(), [](const Message& a, const Message& b) { return a.SenderGroup < b.SenderGroup; });
        for (const Message& message : messages)
        {
            ScriptModule* receiver = _tree ? _tree->FindModuleById(message.Receiver) : nullptr;
            if (!receiver || !receiver->IsValid())
                continue;
            const ScriptMessage direct = { message.TypeName.c_str(), message.Payload.data(), message.PayloadSize, message.SourceID };
            receiver->OnMessage(direct);
        }
    }
}
