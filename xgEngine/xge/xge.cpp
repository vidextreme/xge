// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include <map>
#include <string>
#include <memory>
#include <optional>
#include <unordered_map>
#include <algorithm>
#include <vector>
#include "xgJSON.h"
#include "xgReflectJSON.h"

#include "xgStream.h"
#include "xgPathUtils.h"
#include "xgEngine.h"
#include "xgAudio.h"
#include "xgGameSettings.h"
#include "xgImage.h"
#include "xgNavigation.h"
#include "xgDispatch.h"
#include "xgPhysics.h"
#include "xgPlatformServices.h"
#include "xgSplash.h"
#include "xgUI.h"
#include "xgVersion.h"
#if !XG_PLATFORM_WINDOWS
#include "xgModules.h"
#endif
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <string_view>

namespace
{
    namespace fs = std::filesystem;

    // File name of the config in use, for log messages.
    std::string _configName = "gameconfig.json";

    // Splash progress: module loads share this range of the bar evenly.
    constexpr float ModuleProgressBegin = 0.15f;
    constexpr float ModuleProgressEnd = 0.95f;
    int _startupModuleTotal = 0;
    int _startupModuleIndex = 0;

    enum class ConfigResult
    {
        Loaded,
        Missing,
        Invalid,
    };

    std::string ToUtf8(const fs::path& path)
    {
        const std::u8string text = path.u8string();
        return std::string(text.begin(), text.end());
    }

    fs::path FromUtf8(const char* text)
    {
        return fs::path(reinterpret_cast<const char8_t*>(text));
    }

    fs::path ExecutableDirectory()
    {
        std::string buffer(4096, '\0');
        const size_t length = xg::GetExecutablePath(buffer.data(), buffer.size());
        if (length == 0)
            return fs::current_path();
        buffer.resize(length);
        return FromUtf8(buffer.c_str()).parent_path();
    }

    const char* RendererLabel(const char* module)
    {
        constexpr std::string_view Prefix = "xgRenderer";
        if (!module || !*module)
            return xg::NoRendererLabel;
        return std::string_view(module).starts_with(Prefix) ? module + Prefix.size() : module;
    }

    int CountScriptModules(const xg::JSON& json, const char* key)
    {
        int count = 0;
        const int size = json.GetObjectSize(key);
        for (int i = 0; i < size; ++i)
        {
            ++count;
            xg::JSON entry;
            if (!json.GetObjectItem(key, i, entry))
                continue;
            if (const char* childrenKey = entry.FindKey("children"))
            {
                const std::string children = childrenKey;
                count += CountScriptModules(entry, children.c_str());
            }
        }
        return count;
    }

    std::string FormatGUID(const xg::ResourceGUID& guid)
    {
        char text[xg::ResourceGUIDTextLength + 1] = {};
        std::snprintf(text, sizeof(text), "%016llx%016llx", static_cast<unsigned long long>(guid.Hi), static_cast<unsigned long long>(guid.Lo));
        return text;
    }

    bool LoadGameSettingsFile(const fs::path& path, xg::GameSettings& out)
    {
        std::error_code error;
        if (!fs::is_regular_file(path, error))
            return false;
        xg::FileUnique file = xg::LoadFile(ToUtf8(path).c_str(), xg::FileAccessMode::Read);
        if (!file)
            return false;
        std::vector<uint8_t> bytes(static_cast<size_t>((std::max)(file->Length(), 0L)));
        const int read = bytes.empty() ? 0 : file->Read(bytes.data(), static_cast<int>(bytes.size()));
        file->Close();
        return read == static_cast<int>(bytes.size()) && xg::ReadGameSettings(bytes.data(), bytes.size(), out);
    }
}

// A built game's log, next to its executable (games usually have no console). Not open in the editor, nor in Play
// Standalone, which shares the editor's folder: only a built game has its data next to its executable.
static std::ofstream _playerLog;

void _LogMsg(xg::MessageType _type, const char* _message)
{
    printf("%s\n", _message);
    fflush(stdout);
    if (_playerLog.is_open())
        _playerLog << _message << std::endl;
}

// A physics settings table (the editor writes it from ProjectSettings/Physics.json into GameSettings.xgs, or a config's
// "PhysicsSettings" table): gravity, solver steps, sleeping, the default material, the layer matrix and the fixed
// update clock.
static void ApplyPhysicsTable(xg::Engine& engine, const xg::JSON& table, const char* source)
{
    xg::PhysicsSettings settings = xg::DefaultPhysicsSettings();
    for (int i = 0; i < 3; ++i)
        settings.Gravity[i] = table.GetArrayFloat("gravity", i, settings.Gravity[i]);
    settings.VelocitySteps = static_cast<uint32_t>(table.GetInt("velocitySteps", static_cast<int>(settings.VelocitySteps)));
    settings.PositionSteps = static_cast<uint32_t>(table.GetInt("positionSteps", static_cast<int>(settings.PositionSteps)));
    settings.AllowSleep = table.GetBool("allowSleep", settings.AllowSleep != 0) ? 1u : 0u;
    const char* material = table.GetString("defaultMaterial", "");
    if (material && std::strlen(material) == xg::ResourceGUIDTextLength)
        xg::ParseResourceGUID(material, std::strlen(material), &settings.DefaultMaterial);
    for (uint32_t i = 0; i < xg::PhysicsLayerCount; ++i)
        settings.CollisionMatrix[i] = table.GetArrayUInt("collisionMatrix", static_cast<int>(i), settings.CollisionMatrix[i]);
    struct PhysicsTargets
    {
        xg::Engine* Engine;
        std::vector<xg::PhysicsSystem*> Systems;
    } targets = { &engine, {} };
    engine.VisitScriptModules([](void* user, const xg::ScriptModuleInfo* info)
        {
            auto* targets = static_cast<PhysicsTargets*>(user);
            if (!info || info->ModuleId == 0)
                return;
            xg::PhysicsSystem* physics = targets->Engine->GetSubsystem<xg::PhysicsSystem>(info->ModuleId);
            if (physics && std::find(targets->Systems.begin(), targets->Systems.end(), physics) == targets->Systems.end())
                targets->Systems.push_back(physics);
        }, &targets);
    for (xg::PhysicsSystem* physics : targets.Systems)
        physics->ApplySettings(&settings);
    engine.SetFixedUpdate(table.GetInt("fixedUpdateHz", 0), table.GetInt("maxFixedSteps", 0));
    xg::Log(xg::MessageType::Info, "%s: physics settings: gravity (%.2f, %.2f, %.2f), %u/%u solver steps", source,
        settings.Gravity[0], settings.Gravity[1], settings.Gravity[2], settings.VelocitySteps, settings.PositionSteps);
}

static void ApplyPhysicsSettings(xg::Engine& engine, const xg::JSON& json)
{
    xg::JSON table;
    if (json.GetTable("PhysicsSettings", table))
        ApplyPhysicsTable(engine, table, _configName.c_str());
}

static bool ApplyPhysicsJSON(xg::Engine& engine, std::string text, const char* source)
{
    if (text.empty())
        return false;
    xg::MemoryStreamUnique stream = xg::CreateMemoryStream(text.data(), text.size());
    xg::JSON table;
    if (!stream || !table.Load(*stream))
    {
        xg::Log(xg::MessageType::Warning, "%s: the physics settings can't be read", source);
        return false;
    }
    ApplyPhysicsTable(engine, table, source);
    return true;
}

// A navigation settings table (the editor writes it from ProjectSettings/Navigation.json into GameSettings.xgs, or a
// config's "NavigationSettings" table): the agent types and what each area costs.
static void ApplyNavigationTable(xg::Engine& engine, const xg::JSON& table, const char* source)
{
    xg::NavigationSettings settings = xg::DefaultNavigationSettings();
    const xg::NavigationAgentType standard = settings.AgentTypes[0];
    const int typeCount = (std::min)((std::max)(table.GetArraySize("agentTypes"), 0), static_cast<int>(xg::MaxNavigationAgentTypes));
    if (typeCount > 0)
        settings.AgentTypeCount = 0;
    for (int i = 0; i < typeCount; ++i)
    {
        xg::JSON type;
        if (!table.GetArrayItem("agentTypes", i, type))
            continue;
        xg::NavigationAgentType& target = settings.AgentTypes[settings.AgentTypeCount++];
        target.ID = static_cast<uint32_t>((std::max)(type.GetInt("id", i), 0));
        target.Radius = type.GetFloat("radius", standard.Radius);
        target.Height = type.GetFloat("height", standard.Height);
        target.StepHeight = type.GetFloat("stepHeight", standard.StepHeight);
        target.MaxSlope = type.GetFloat("maxSlope", standard.MaxSlope);
    }
    for (int i = 0; i < table.GetArraySize("areas"); ++i)
    {
        xg::JSON area;
        if (!table.GetArrayItem("areas", i, area))
            continue;
        const int id = area.GetInt("id", -1);
        if (id >= 0 && id < static_cast<int>(xg::NavigationAreaCount))
            settings.AreaCosts[id] = (std::max)(area.GetFloat("cost", 1.0f), 1.0f);
    }
    struct NavigationTargets
    {
        xg::Engine* Engine;
        std::vector<xg::NavigationSystem*> Systems;
    } targets = { &engine, {} };
    engine.VisitScriptModules([](void* user, const xg::ScriptModuleInfo* info)
        {
            auto* targets = static_cast<NavigationTargets*>(user);
            if (!info || info->ModuleId == 0)
                return;
            xg::NavigationSystem* navigation = targets->Engine->GetSubsystem<xg::NavigationSystem>(info->ModuleId);
            if (navigation && std::find(targets->Systems.begin(), targets->Systems.end(), navigation) == targets->Systems.end())
                targets->Systems.push_back(navigation);
        }, &targets);
    for (xg::NavigationSystem* navigation : targets.Systems)
        navigation->SetSettings(&settings);
    xg::Log(xg::MessageType::Info, "%s: navigation settings: %u agent type(s)", source, settings.AgentTypeCount);
}

static void ApplyNavigationSettings(xg::Engine& engine, const xg::JSON& json)
{
    xg::JSON table;
    if (json.GetTable("NavigationSettings", table))
        ApplyNavigationTable(engine, table, _configName.c_str());
}

static bool ApplyNavigationJSON(xg::Engine& engine, std::string text, const char* source)
{
    if (text.empty())
        return false;
    xg::MemoryStreamUnique stream = xg::CreateMemoryStream(text.data(), text.size());
    xg::JSON table;
    if (!stream || !table.Load(*stream))
    {
        xg::Log(xg::MessageType::Warning, "%s: the navigation settings can't be read", source);
        return false;
    }
    ApplyNavigationTable(engine, table, source);
    return true;
}

// An audio settings table (the editor writes it from ProjectSettings/Audio.json into GameSettings.xgs, or a config's
// "AudioSettings" table): the voice limit and the mixer's buses.
static void ApplyAudioTable(xg::Engine& engine, const xg::JSON& table, const char* source)
{
    struct BusText
    {
        std::string Name;
        std::string Output;
    };
    const int count = (std::max)(table.GetArraySize("buses"), 0);
    std::vector<BusText> texts(static_cast<size_t>(count));
    std::vector<xg::AudioBusSettings> buses;
    for (int i = 0; i < count; ++i)
    {
        xg::JSON bus;
        if (!table.GetArrayItem("buses", i, bus))
            continue;
        BusText& text = texts[static_cast<size_t>(i)];
        text.Name = bus.GetString("name", "");
        text.Output = bus.GetString("output", "");
        const std::string whenFull = bus.GetString("whenFull", "");
        xg::AudioBusSettings settings = {};
        settings.Name = text.Name.c_str();
        settings.Output = text.Output.c_str();
        settings.Volume = bus.GetFloat("volume", 1.0f);
        settings.Flags = bus.GetBool("mute") ? xg::AudioBusFlags::Mute : 0u;
        settings.MaxVoices = static_cast<uint32_t>((std::max)(bus.GetInt("maxVoices"), 0));
        settings.WhenFull = whenFull == "dontPlay" ? xg::AudioBusFull::DontPlay : whenFull == "stopQuietest" ? xg::AudioBusFull::StopQuietest : xg::AudioBusFull::StopOldest;
        buses.push_back(settings);
    }
    xg::AudioMixerSettings mixer = {};
    mixer.Size = sizeof(xg::AudioMixerSettings);
    mixer.MaxVoices = static_cast<uint32_t>((std::max)(table.GetInt("maxVoices", static_cast<int>(xg::DefaultMaxVoices)), 1));
    mixer.Buses = buses.data();
    mixer.BusCount = static_cast<uint32_t>(buses.size());
    mixer.RaysPerFrame = static_cast<uint32_t>((std::max)(table.GetInt("raysPerFrame", static_cast<int>(xg::DefaultOcclusionRays)), 0));
    mixer.OcclusionLayers = ~0u;
    for (int i = 0; i < table.GetArraySize("ignoredLayers"); ++i)
        mixer.OcclusionLayers &= ~(1u << (table.GetArrayUInt("ignoredLayers", i) % xg::PhysicsLayerCount));
    struct AudioTargets
    {
        xg::Engine* Engine;
        std::vector<xg::AudioSystem*> Systems;
    } targets = { &engine, {} };
    engine.VisitScriptModules([](void* user, const xg::ScriptModuleInfo* info)
        {
            auto* targets = static_cast<AudioTargets*>(user);
            if (!info || info->ModuleId == 0)
                return;
            xg::AudioSystem* audio = targets->Engine->GetSubsystem<xg::AudioSystem>(info->ModuleId);
            if (audio && std::find(targets->Systems.begin(), targets->Systems.end(), audio) == targets->Systems.end())
                targets->Systems.push_back(audio);
        }, &targets);
    for (xg::AudioSystem* audio : targets.Systems)
        audio->ApplyMixer(&mixer);
    xg::Log(xg::MessageType::Info, "%s: audio settings: %u bus(es), %u voices, %u rays on layers %08x", source, mixer.BusCount, mixer.MaxVoices, mixer.RaysPerFrame, mixer.OcclusionLayers);
}

static void ApplyAudioSettings(xg::Engine& engine, const xg::JSON& json)
{
    xg::JSON table;
    if (json.GetTable("AudioSettings", table))
        ApplyAudioTable(engine, table, _configName.c_str());
}

static bool ApplyAudioJSON(xg::Engine& engine, std::string text, const char* source)
{
    if (text.empty())
        return false;
    xg::MemoryStreamUnique stream = xg::CreateMemoryStream(text.data(), text.size());
    xg::JSON table;
    if (!stream || !table.Load(*stream))
    {
        xg::Log(xg::MessageType::Warning, "%s: the audio settings can't be read", source);
        return false;
    }
    ApplyAudioTable(engine, table, source);
    return true;
}

// The UI settings a player gets from its GameSettings.xgs: the theme, the size documents are made for and the fallback fonts.
static void ApplyUIJSON(xg::Engine& engine, std::string text, const char* source)
{
    if (text.empty())
        return;
    xg::MemoryStreamUnique stream = xg::CreateMemoryStream(text.data(), text.size());
    xg::JSON table;
    if (!stream || !table.Load(*stream))
    {
        xg::Log(xg::MessageType::Warning, "%s: the UI settings can't be read", source);
        return;
    }
    const auto parse = [](const std::string& guid, xg::ResourceGUID* out)
    {
        return guid.size() == xg::ResourceGUIDTextLength && xg::ParseResourceGUID(guid.c_str(), guid.size(), out);
    };
    xg::ResourceGUID theme = {};
    parse(table.GetString("theme", ""), &theme);
    std::vector<xg::ResourceGUID> fonts;
    const std::string list = table.GetString("fallbackFonts", "");
    for (size_t at = 0; at < list.size();)
    {
        const size_t end = (std::min)(list.find(',', at), list.size());
        xg::ResourceGUID font = {};
        if (parse(list.substr(at, end - at), &font))
            fonts.push_back(font);
        at = end + 1;
    }
    struct UITargets
    {
        xg::Engine* Engine;
        std::vector<xg::ui::UISystem*> Systems;
    } targets = { &engine, {} };
    engine.VisitScriptModules([](void* user, const xg::ScriptModuleInfo* info)
        {
            auto* targets = static_cast<UITargets*>(user);
            if (!info || info->ModuleId == 0)
                return;
            xg::ui::UISystem* ui = targets->Engine->GetSubsystem<xg::ui::UISystem>(info->ModuleId);
            if (ui && std::find(targets->Systems.begin(), targets->Systems.end(), ui) == targets->Systems.end())
                targets->Systems.push_back(ui);
        }, &targets);
    for (xg::ui::UISystem* ui : targets.Systems)
    {
        ui->SetReferenceSize(table.GetFloat("referenceWidth", 1920.0f), table.GetFloat("referenceHeight", 1080.0f));
        ui->SetFallbackFonts(fonts.data(), static_cast<uint32_t>(fonts.size()));
        ui->SetDefaultTheme(&theme);
    }
    xg::Log(xg::MessageType::Info, "%s: UI settings: made for %.0fx%.0f, %u fallback font(s)", source,
        table.GetFloat("referenceWidth", 1920.0f), table.GetFloat("referenceHeight", 1080.0f), static_cast<uint32_t>(fonts.size()));
}

static ConfigResult LoadGameConfig(xg::Engine& engine, const char* path, xg::JSON& json, xg::EngineConfig& config, xg::ReflectStringStore& strings)
{
    const xg::TypeSchema* schema = engine.GetTypeRegistry()->Get(xg::EngineConfig::TypeName);
    if (!schema)
    {
        xg::Log(xg::MessageType::Warning, "%s is not registered, using default config", xg::EngineConfig::TypeName);
        return ConfigResult::Invalid;
    }

    xg::FileUnique file = xg::LoadFile(path, xg::FileAccessMode::Read);
    if (!file)
        return ConfigResult::Missing;

    const bool loaded = json.Load(*file);
    file->Close();
    if (!loaded)
        return ConfigResult::Invalid;

    if (json.Has(xg::EngineConfig::TypeName))
    {
        xg::ReadReflected(json, *schema, &config, strings, xg::EngineConfig::TypeName);
    }
    else
    {
        xg::Log(xg::MessageType::Warning, "%s has no \"%s\" table; reading engine settings from the top level (deprecated)",
            path, xg::EngineConfig::TypeName);
        xg::ReadReflected(json, *schema, &config, strings);
    }
    xg::Log(xg::MessageType::Info, "%s: %s", path, xg::DescribeReflected(*schema, &config).c_str());
    return ConfigResult::Loaded;
}

// Loads the module tree stored as an object under key: each member's name is the module id and its value is either
// the module path (string) or { "path", "group", "dispatchgroup", "paused", "children" }. group/dispatchgroup default
// to the parent's. An entry without a path (an object without "path", null or "") is a null node: no code, only a
// place in the tree. Members load in file order; a parent's Init runs before its children load.
static int LoadScriptModules(xg::Engine& engine, const xg::JSON& json, const char* key, xg::ScriptModule* parent,
    const char* inheritedGroup, const char* inheritedDispatch, xg::ReflectStringStore& strings)
{
    const xg::TypeSchema* schema = engine.GetTypeRegistry()->Get(xg::ScriptModuleDesc::TypeName);
    if (!schema)
    {
        xg::Log(xg::MessageType::Error, "%s is not registered; cannot load script modules", xg::ScriptModuleDesc::TypeName);
        return 0;
    }

    int loaded = 0;
    const int count = json.GetObjectSize(key);
    for (int i = 0; i < count; ++i)
    {
        xg::ScriptModuleDesc desc;
        desc.Id = strings.Store(json.GetObjectKey(key, i));
        xg::JSON entry;
        const bool hasEntry = json.GetObjectItem(key, i, entry);
        if (hasEntry)
            xg::ReadReflected(entry, *schema, &desc, strings);
        else if (const char* path = json.GetObjectString(key, i))
            desc.Path = path[0] ? strings.Store(path) : nullptr;
        if (!desc.Group)
            desc.Group = inheritedGroup;
        if (!desc.DispatchGroup)
            desc.DispatchGroup = inheritedDispatch;
        const float progress = ModuleProgressBegin + (ModuleProgressEnd - ModuleProgressBegin)
            * static_cast<float>(_startupModuleIndex++) / static_cast<float>((std::max)(_startupModuleTotal, 1));
        const std::string step = std::string("Loading module ") + desc.Id;
        engine.ReportStartup(step.c_str(), desc.Path ? desc.Path : "", progress);
        xg::ScriptModule* module = engine.AddScriptModule(desc.Id, desc.Path, parent, desc.Group);
        if (!module)
        {
            xg::Log(xg::MessageType::Error, "%s: failed to load module %s (%s); skipping its children", _configName.c_str(), desc.Id,
                desc.Path ? desc.Path : "null node");
            continue;
        }
        xg::Log(xg::MessageType::Info, "Module %s from %s (group %s, dispatch %s)%s", desc.Id, _configName.c_str(),
            desc.Group ? desc.Group : "default", desc.DispatchGroup ? desc.DispatchGroup : "-", desc.Path ? "" : " (null node)");
        if (engine.Splash)
            if (const xg::AudioSystem* audio = engine.GetSubsystem<xg::AudioSystem>(module))
                engine.Splash->SetAudio(audio->GetBackendName());
        if (desc.Paused)
            engine.SetModulePaused(desc.Id, true);
        if (desc.DispatchGroup)
            engine.SetModuleDispatchGroup(desc.Id, desc.DispatchGroup);
        ++loaded;
        if (!hasEntry)
            continue;
        const char* childrenKey = entry.FindKey("children");
        if (childrenKey)
        {
            const std::string children = childrenKey;
            loaded += LoadScriptModules(engine, entry, children.c_str(), module, desc.Group, desc.DispatchGroup, strings);
        }
    }
    return loaded;
}

// The Dispatch Graph's groups (the editor writes them from ProjectSettings/Dispatch.json into GameSettings.xgs, or a
// config's "DispatchSettings" table): "BeforePhysics" and "AfterPhysics", each a list of { "Name", "After", "Parallel", "Enabled" }.
static void ApplyDispatchTable(xg::Engine& engine, const xg::JSON& table, const char* source)
{
    struct GroupText
    {
        std::string Name;
        std::vector<std::string> After;
        std::vector<const char*> AfterNames;
    };
    std::vector<std::unique_ptr<GroupText>> texts;
    std::vector<xg::DispatchGroupDesc> groups;
    for (const xg::DispatchFlow flow : { xg::DispatchFlow::BeforePhysics, xg::DispatchFlow::AfterPhysics })
    {
        const char* key = flow == xg::DispatchFlow::BeforePhysics ? "BeforePhysics" : "AfterPhysics";
        for (int i = 0; i < table.GetArraySize(key); ++i)
        {
            xg::JSON entry;
            if (!table.GetArrayItem(key, i, entry))
                continue;
            auto text = std::make_unique<GroupText>();
            text->Name = entry.GetString("Name", "");
            for (int a = 0; a < entry.GetArraySize("After"); ++a)
                if (const char* name = entry.GetArrayString("After", a, nullptr))
                    text->After.emplace_back(name);
            for (const std::string& name : text->After)
                text->AfterNames.push_back(name.c_str());
            xg::DispatchGroupDesc group = {};
            group.Name = text->Name.c_str();
            group.After = text->AfterNames.data();
            group.AfterCount = static_cast<uint32_t>(text->AfterNames.size());
            group.Flow = flow;
            group.Flags = (entry.GetBool("Parallel") ? static_cast<uint32_t>(xg::DispatchGroupFlags::Parallel) : 0u)
                | (entry.GetBool("Enabled", true) ? 0u : static_cast<uint32_t>(xg::DispatchGroupFlags::Off));
            groups.push_back(group);
            texts.push_back(std::move(text));
        }
    }
    struct DispatchTargets
    {
        xg::Engine* Engine;
        std::vector<xg::DispatchGraph*> Graphs;
    } targets = { &engine, {} };
    engine.VisitScriptModules([](void* user, const xg::ScriptModuleInfo* info)
        {
            auto* targets = static_cast<DispatchTargets*>(user);
            if (!info || info->ModuleId == 0)
                return;
            xg::DispatchGraph* graph = targets->Engine->GetSubsystem<xg::DispatchGraph>(info->ModuleId);
            if (graph && std::find(targets->Graphs.begin(), targets->Graphs.end(), graph) == targets->Graphs.end())
                targets->Graphs.push_back(graph);
        }, &targets);
    char error[256] = {};
    for (xg::DispatchGraph* graph : targets.Graphs)
    {
        if (graph->SetGroups(groups.data(), static_cast<uint32_t>(groups.size()), error, sizeof(error)))
            xg::Log(xg::MessageType::Info, "%s: dispatch graph: %u group(s)", source, graph->GetGroupCount());
        else
            xg::Log(xg::MessageType::Error, "%s: the dispatch graph can't be used: %s", source, error);
    }
}

static void ApplyDispatchSettings(xg::Engine& engine, const xg::JSON& json)
{
    xg::JSON table;
    if (json.GetTable("DispatchSettings", table))
        ApplyDispatchTable(engine, table, _configName.c_str());
}

static bool ApplyDispatchJSON(xg::Engine& engine, std::string text, const char* source)
{
    if (text.empty())
        return false;
    xg::MemoryStreamUnique stream = xg::CreateMemoryStream(text.data(), text.size());
    xg::JSON table;
    if (!stream || !table.Load(*stream))
    {
        xg::Log(xg::MessageType::Warning, "%s: the dispatch graph can't be read", source);
        return false;
    }
    ApplyDispatchTable(engine, table, source);
    return true;
}

// How a game's window starts and what version it is (the GSPL table of GameSettings.xgs).
struct PlayerSettings
{
    std::string StartsAs;
    std::string Version;
    int BuildNumber = 0;
    // Missing: the engine's own.
    std::optional<int> LightShadowAtlas;
    std::optional<int> ShadowResolution;
    std::optional<int> SoftShadows;
    std::optional<int> AntiAliasing;
    std::string RenderMood;
};

static PlayerSettings ReadPlayerSettings(std::string text)
{
    PlayerSettings settings;
    if (text.empty())
        return settings;
    xg::MemoryStreamUnique stream = xg::CreateMemoryStream(text.data(), text.size());
    xg::JSON table;
    if (!stream || !table.Load(*stream))
    {
        xg::Log(xg::MessageType::Warning, "%s: the window and version settings can't be read", xg::GameSettingsFileName);
        return settings;
    }
    settings.StartsAs = table.GetString("startsAs", "");
    settings.Version = table.GetString("version", "");
    settings.BuildNumber = table.GetInt("buildNumber");
    if (const int size = table.GetInt("lightShadowAtlas", -1); size >= 0)
        settings.LightShadowAtlas = size;
    if (const int size = table.GetInt("shadowResolution"); size > 0)
        settings.ShadowResolution = size;
    if (const int way = table.GetInt("softShadows", -1); way >= 0)
        settings.SoftShadows = way;
    if (const int way = table.GetInt("antiAliasing", -1); way >= 0)
        settings.AntiAliasing = way;
    settings.RenderMood = table.GetString("renderMood", "");
    return settings;
}

// A built game's icon.png, where the program itself can't have an icon (Linux).
static void SetWindowIcon(xg::Window& window, const fs::path& path)
{
    std::error_code error;
    xg::ImageRGBA image = {};
    if (!fs::is_regular_file(path, error) || !xg::LoadImageRGBA(ToUtf8(path).c_str(), &image))
        return;
    window.SetIconRGBA(image.Pixels, image.Width, image.Height);
    xg::FreeImageRGBA(&image);
}

// Runs the editor, or a game. Outside Windows, the shipped configs may ask for a renderer the system doesn't have. The build
// names the one to use instead (XGE_DEFAULT_RENDERER), and without any renderer the UI still draws.
static int RunEngine(int argc, char** argv)
{
    xg::Engine engine;
    engine.AddLogCallback(_LogMsg);
    xg::SetLogger(engine.GetLogger());
    xg::SetLogModule("root");

    fs::path configPath = ExecutableDirectory() / "gameconfig.json";
    bool explicitConfig = false;
    for (int i = 1; i + 1 < argc; ++i)
    {
        if (std::strcmp(argv[i], "--config") == 0)
        {
            configPath = fs::path(argv[++i]);
            explicitConfig = true;
        }
    }
    std::error_code pathError;
    configPath = fs::absolute(configPath, pathError).lexically_normal();
    _configName = ToUtf8(configPath.filename());
    const std::string configPathUtf8 = ToUtf8(configPath);

    xg::ReflectStringStore configStrings;
    xg::EngineConfig config;
    xg::JSON gameConfig;
    const ConfigResult configResult = LoadGameConfig(engine, configPathUtf8.c_str(), gameConfig, config, configStrings);
    if (configResult != ConfigResult::Loaded)
    {
        const char* problem = configResult == ConfigResult::Missing ? "not found" : "could not be read as a valid config";
        if (explicitConfig)
        {
            xg::Log(xg::MessageType::Error, "Config %s %s (--config)", configPathUtf8.c_str(), problem);
            return 1;
        }
        xg::Log(xg::MessageType::Warning, "Config %s %s, using default settings", configPathUtf8.c_str(), problem);
    }
    else
    {
        xg::Log(xg::MessageType::Info, "Config: %s", configPathUtf8.c_str());
    }

    std::string projectPath;
    if (config.ProjectPath && *config.ProjectPath)
        projectPath = ToUtf8((configPath.parent_path() / FromUtf8(config.ProjectPath)).lexically_normal());
    std::string dataPath;
    if (config.DataPath && *config.DataPath)
        dataPath = ToUtf8((configPath.parent_path() / FromUtf8(config.DataPath)).lexically_normal());
    std::string newProjectPath;
    std::string buildGamePath;
    std::string buildProfile;
    for (int i = 1; i < argc; ++i)
    {
        if (std::strcmp(argv[i], "--build-game") == 0)
        {
            config.BuildGame = true;
            if (i + 1 < argc && std::strncmp(argv[i + 1], "--", 2) != 0)
                buildGamePath = ToUtf8(fs::absolute(fs::path(argv[++i]), pathError).lexically_normal());
            continue;
        }
        if (i + 1 >= argc)
            break;
        if (std::strcmp(argv[i], "--project") == 0)
            projectPath = ToUtf8(fs::absolute(fs::path(argv[++i]), pathError).lexically_normal());
        else if (std::strcmp(argv[i], "--new-project") == 0)
            newProjectPath = projectPath = ToUtf8(fs::absolute(fs::path(argv[++i]), pathError).lexically_normal());
        else if (std::strcmp(argv[i], "--build-profile") == 0)
        {
            buildProfile = ToUtf8(fs::path(argv[++i]));
            config.BuildGame = true;
        }
        else if (std::strcmp(argv[i], "--config") == 0)
            ++i;
    }
    for (int i = 1; i < argc; ++i)
    {
        if (std::strcmp(argv[i], "--no-script-build") == 0)
            config.ProjectAutoBuild = false;
        else if (std::strcmp(argv[i], "--no-splash") == 0)
            config.Splash = false;
    }
    if (!newProjectPath.empty())
        newProjectPath = projectPath;

    xg::GameSettings gameSettings;
    PlayerSettings player;
    std::string startScene;
    std::string renderPipeline;
    config.StartScene = nullptr;
    config.PlayerView = false;
    bool isBuiltGame = false;
    const bool hasGameSettings = !dataPath.empty() && LoadGameSettingsFile(FromUtf8(dataPath.c_str()) / xg::GameSettingsFileName, gameSettings);
    if (hasGameSettings)
    {
        config.PlayerView = !config.EditorUI;
        isBuiltGame = config.PlayerView && FromUtf8(dataPath.c_str()).parent_path() == ExecutableDirectory();
        if (isBuiltGame)
            _playerLog.open(ExecutableDirectory() / "player.log", std::ios::trunc);
        player = ReadPlayerSettings(gameSettings.PlayerJSON);
        if (!player.Version.empty())
            xg::Log(xg::MessageType::Info, "%s %s (build %d)", gameSettings.WindowTitle.c_str(), player.Version.c_str(), player.BuildNumber);
        const xg::GameSettingsHeader& header = gameSettings.Header;
        if (!gameSettings.WindowTitle.empty())
            config.WindowTitle = gameSettings.WindowTitle.c_str();
        if (header.WindowWidth > 0 && header.WindowHeight > 0)
        {
            config.WindowWidth = header.WindowWidth;
            config.WindowHeight = header.WindowHeight;
        }
        if (const char* tier = xg::GameSettingsTierName(header.RenderTier))
            config.RenderTier = tier;
        if (player.LightShadowAtlas)
            config.LightShadowAtlas = *player.LightShadowAtlas;
        if (player.ShadowResolution)
            config.ShadowResolution = *player.ShadowResolution;
        if (player.SoftShadows)
            config.SoftShadows = *player.SoftShadows;
        if (player.AntiAliasing)
            config.AntiAliasing = *player.AntiAliasing;
        renderPipeline = xg::IsZero(header.RenderPipeline) ? std::string() : FormatGUID(header.RenderPipeline);
        config.RenderPipeline = renderPipeline.empty() ? nullptr : renderPipeline.c_str();
        config.RenderMood = player.RenderMood.empty() ? nullptr : player.RenderMood.c_str();
        startScene = xg::IsZero(header.StartScene) ? std::string() : FormatGUID(header.StartScene);
        config.StartScene = startScene.empty() ? nullptr : startScene.c_str();
        xg::Log(xg::MessageType::Info, "%s: start scene %s, window %dx%d, tier %s", xg::GameSettingsFileName,
            startScene.empty() ? "none" : startScene.c_str(), config.WindowWidth, config.WindowHeight, config.RenderTier ? config.RenderTier : "default");
    }
    else if (!dataPath.empty())
    {
        xg::Log(xg::MessageType::Warning, "No readable %s in %s; using the config's settings", xg::GameSettingsFileName, dataPath.c_str());
    }

    const fs::path exeDirectory = ExecutableDirectory();
    if (fs::current_path(pathError) != exeDirectory)
    {
        fs::current_path(exeDirectory, pathError);
        if (!pathError)
            xg::Log(xg::MessageType::Info, "Working directory: %s", ToUtf8(exeDirectory).c_str());
    }
#if !XG_PLATFORM_WINDOWS
    const auto missing = [&pathError](const char* module) {
        char path[4096];
        return xg::ToPlatformModulePath(module, path, sizeof(path)) && !fs::exists(FromUtf8(path), pathError);
    };
    if (missing(config.RendererModule))
    {
        const char* replacement = XGE_DEFAULT_RENDERER[0] != '\0' && !missing(XGE_DEFAULT_RENDERER) ? XGE_DEFAULT_RENDERER : nullptr;
        if (replacement)
            xg::Log(xg::MessageType::Info, "Renderer %s isn't available on this platform; using %s", config.RendererModule, replacement);
        else
            xg::Log(xg::MessageType::Warning, "Renderer %s isn't available on this platform; drawing the UI only (no 3D views)", config.RendererModule);
        config.RendererModule = replacement;
    }
#endif
    config.ProjectPath = projectPath.empty() ? nullptr : projectPath.c_str();
    config.ConfigPath = configResult == ConfigResult::Loaded ? configPathUtf8.c_str() : nullptr;
    config.NewProjectPath = newProjectPath.empty() ? nullptr : newProjectPath.c_str();
    config.DataPath = dataPath.empty() ? nullptr : dataPath.c_str();
    config.BuildGamePath = buildGamePath.empty() ? nullptr : buildGamePath.c_str();
    config.BuildProfile = buildProfile.empty() ? nullptr : buildProfile.c_str();
    if (config.ProjectPath)
        xg::Log(xg::MessageType::Info, "Project: %s%s", config.ProjectPath, config.NewProjectPath ? " (new)" : "");

    if (config.Splash)
    {
        const std::string projectName = projectPath.empty() ? std::string() : ToUtf8(FromUtf8(projectPath.c_str()).filename());
        xg::SplashDesc splash = {};
        splash.Size = sizeof(splash);
        splash.Title = "xge";
        splash.Tagline = "Cross-Game Engine";
        splash.Version = XGE_VERSION;
        splash.Config = XGE_BUILD_CONFIG;
        splash.Renderer = RendererLabel(config.RendererModule);
        splash.Project = projectName.c_str();
        splash.Copyright = "\xC2\xA9 2026 John David Uy \xC2\xB7 MIT";
        splash.LogoPath = "../editor/splash-mark.png";
        splash.FontDirectory = "../editor/fonts";
        engine.Splash = xg::NewSplashScreen(splash);
        if (!engine.Splash)
            xg::Log(xg::MessageType::Warning, "Splash screen unavailable");
    }
    _startupModuleTotal = CountScriptModules(gameConfig, "ScriptModules");

    engine.ReportStartup("Creating main window", "", 0.03f);
    const char* windowTitle = (config.WindowTitle && *config.WindowTitle) ? config.WindowTitle : "xgEngine";
    engine.MainWindow = xg::NewWindow(windowTitle, config.WindowWidth > 0 ? config.WindowWidth : 1280,
        config.WindowHeight > 0 ? config.WindowHeight : 720, engine.Splash ? xg::WindowCreateFlagsHidden : 0u);
    if (isBuiltGame && engine.MainWindow)
        SetWindowIcon(*engine.MainWindow, ExecutableDirectory() / "icon.png");
    if (config.PlayerView && player.StartsAs == "maximised")
        engine.MainWindow->Maximize();
    else if (config.PlayerView && player.StartsAs == "fullscreen")
        engine.MainWindow->SetFullscreen(true);
    const bool hasRenderer = config.RendererModule && *config.RendererModule;
    engine.ReportStartup(hasRenderer ? "Creating renderer" : "Starting engine",
        hasRenderer ? (std::string(config.RendererModule) + ".dll").c_str() : "", 0.07f);
    if (!engine.Initialize(config))
    {
        if (isBuiltGame && hasRenderer && !engine.GetRenderer())
        {
            const std::string text = std::string(windowTitle) + " can't start on this computer: it needs a graphics card, with a current driver.\n\nplayer.log, next to the game, has the details.";
            engine.MainWindow.reset();
            xg::ShowErrorMessage(windowTitle, text.c_str());
        }
        return -1;
    }
    if (engine.Splash && engine.GetRenderer())
        engine.Splash->SetRenderer(engine.GetRenderer()->GetLabel());

    if (LoadScriptModules(engine, gameConfig, "ScriptModules", nullptr, nullptr, nullptr, configStrings) == 0)
        xg::Log(xg::MessageType::Error, "%s: no script modules loaded (add a \"ScriptModules\" table)", _configName.c_str());
    if (!hasGameSettings || !ApplyPhysicsJSON(engine, gameSettings.PhysicsJSON, xg::GameSettingsFileName))
        ApplyPhysicsSettings(engine, gameConfig);
    if (!hasGameSettings || !ApplyAudioJSON(engine, gameSettings.AudioJSON, xg::GameSettingsFileName))
        ApplyAudioSettings(engine, gameConfig);
    if (!hasGameSettings || !ApplyNavigationJSON(engine, gameSettings.NavigationJSON, xg::GameSettingsFileName))
        ApplyNavigationSettings(engine, gameConfig);
    if (!hasGameSettings || !ApplyDispatchJSON(engine, gameSettings.DispatchJSON, xg::GameSettingsFileName))
        ApplyDispatchSettings(engine, gameConfig);
    ApplyUIJSON(engine, gameSettings.UIJSON, xg::GameSettingsFileName);

	xg::Log(xg::MessageType::Info, "Initialization complete. Entering main loop.");

    //
    // Run engine loop
    //
    engine.Run();

    //
    // Shutdown
    //
    engine.Shutdown();
    
    return engine.GetExitCode();
}

// xge.exe, or xgGameMain.dll, which a built Windows game's launcher (xgGameLauncher) loads from the game's bin folder.
#ifdef XGE_GAME_MAIN
extern "C" __declspec(dllexport) int XG_RunGame(int argc, char** argv)
#else
int main(int argc, char** argv)
#endif
{
    return RunEngine(argc, argv);
}
