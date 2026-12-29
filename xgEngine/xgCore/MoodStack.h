// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Which moods lie over the project's, and how much: the loaded scenes with the one in use, the fade between scenes, and
// the moods scripts pushed. No engine services, so the headless verify suite tests it directly.
#pragma once
#include <algorithm>
#include <cstdint>
#include <vector>
#include "xgRenderScene.h"

namespace xg
{
    class MoodStack
    {
    public:
        // One scene's part in the look, bottom to top: each covers the ones below by its weight. A zero mood stands for
        // the project's look alone.
        struct Look
        {
            ResourceGUID Mood = {};
            uint32_t Scene = 0;
            float Weight = 1.0f;
            float Duration = 0.0f;
            float Elapsed = 0.0f;
        };

        // A mood a script pushed: an asset, or a mood made by a script (Script, an id of its owner).
        struct Pushed
        {
            uint64_t Id = 0;
            uint32_t ModuleId = 0;
            ResourceGUID Asset = {};
            uint64_t Script = 0;
            float Weight = 0.0f;
            float From = 0.0f;
            float To = 1.0f;
            float Duration = 0.0f;
            float Elapsed = 0.0f;
        };

        // Scene ids grow in the order they are given out, so the higher id was requested later.
        uint32_t ReserveSceneId() { return _nextScene++; }

        void SetScenes(uint32_t moduleId, const SceneRenderSettings* scenes, uint32_t count)
        {
            const std::vector<Scene> before = _scenes;
            Erase(moduleId);
            for (uint32_t i = 0; scenes && i < count; ++i)
                _scenes.push_back({ moduleId, WithId(scenes[i]) });
            Reconcile(before);
        }

        void AddScene(uint32_t moduleId, const SceneRenderSettings& scene)
        {
            const std::vector<Scene> before = _scenes;
            _scenes.push_back({ moduleId, WithId(scene) });
            Reconcile(before);
        }

        bool RemoveScene(uint32_t moduleId, uint32_t id)
        {
            const std::vector<Scene> before = _scenes;
            _scenes.erase(std::remove_if(_scenes.begin(), _scenes.end(), [&](const Scene& s) { return s.ModuleId == moduleId && s.Settings.Id == id; }), _scenes.end());
            if (_scenes.size() == before.size())
                return false;
            Reconcile(before);
            return true;
        }

        // Drops everything a module loaded or pushed and ends every scene fade at once.
        void Clear(uint32_t moduleId)
        {
            const std::vector<Scene> before = _scenes;
            Erase(moduleId);
            Reconcile(before);
            _looks.erase(_looks.begin(), _looks.end() - 1);
            _looks.front() = { _looks.front().Mood, _looks.front().Scene };
            _pushed.erase(std::remove_if(_pushed.begin(), _pushed.end(), [&](const Pushed& p) { return p.ModuleId == moduleId; }), _pushed.end());
        }

        uint32_t CopyScenes(SceneRenderSettings* out, uint32_t capacity) const
        {
            for (size_t i = 0; out && i < _scenes.size() && i < capacity; ++i)
                out[i] = _scenes[i].Settings;
            return static_cast<uint32_t>(_scenes.size());
        }

        // The settings of the scene in use; null when no scene has a pipeline or a mood.
        const SceneRenderSettings* InUse() const { return _current.Id != 0 ? &_current : nullptr; }

        uint64_t Push(uint32_t moduleId, const ResourceGUID& asset, uint64_t script, float fade)
        {
            Pushed added;
            added.Id = _nextPushed++;
            added.ModuleId = moduleId;
            added.Asset = asset;
            added.Script = script;
            _pushed.push_back(added);
            FadeTo(_pushed.back(), 1.0f, fade);
            return added.Id;
        }

        // Fades a pushed mood out from the weight it has; false when it is gone already.
        bool Pop(uint64_t id, float fade)
        {
            const auto at = std::find_if(_pushed.begin(), _pushed.end(), [id](const Pushed& p) { return p.Id == id; });
            if (at == _pushed.end())
                return false;
            FadeTo(*at, 0.0f, fade);
            if (at->Weight <= 0.0f)
                _pushed.erase(at);
            return true;
        }

        // How much a pushed mood counts now; negative once it is gone.
        float WeightOf(uint64_t id) const
        {
            for (const Pushed& p : _pushed)
                if (p.Id == id)
                    return p.Weight;
            return -1.0f;
        }

        bool IsPushed(uint64_t script) const
        {
            return std::any_of(_pushed.begin(), _pushed.end(), [script](const Pushed& p) { return p.Script == script; });
        }

        // Moves the fades on by dt seconds. ready(guid) says whether a mood asset can be drawn (or never will be): a fade
        // to one that still loads waits for it.
        template <typename Ready>
        void Update(float dt, Ready&& ready)
        {
            size_t covered = 0;
            for (size_t i = 1; i < _looks.size(); ++i)
            {
                Look& look = _looks[i];
                if (look.Elapsed > 0.0f || IsZeroGuid(look.Mood) || ready(look.Mood))
                    look.Elapsed += dt;
                look.Weight = Fraction(look.Elapsed, look.Duration);
                if (look.Weight >= 1.0f)
                    covered = i;
            }
            _looks.erase(_looks.begin(), _looks.begin() + static_cast<std::ptrdiff_t>(covered));
            for (Pushed& p : _pushed)
            {
                if (p.Duration <= 0.0f)
                    continue;
                if (p.Elapsed > 0.0f || p.To == 0.0f || p.Script != 0 || ready(p.Asset))
                    p.Elapsed += dt;
                const float t = Fraction(p.Elapsed, p.Duration);
                p.Weight = p.From + (p.To - p.From) * t;
                if (t >= 1.0f)
                {
                    p.Weight = p.To;
                    p.Duration = 0.0f;
                }
            }
            _pushed.erase(std::remove_if(_pushed.begin(), _pushed.end(), [](const Pushed& p) { return p.To == 0.0f && p.Duration <= 0.0f; }), _pushed.end());
        }

        const std::vector<Look>& Looks() const { return _looks; }
        // In the order they were pushed; a later one covers an earlier one.
        const std::vector<Pushed>& PushedMoods() const { return _pushed; }

    private:
        static constexpr size_t MaxLooks = 8;

        struct Scene
        {
            uint32_t ModuleId = 0;
            SceneRenderSettings Settings = {};
        };

        static bool IsZeroGuid(const ResourceGUID& guid) { return guid.Hi == 0 && guid.Lo == 0; }
        static float Fraction(float elapsed, float duration) { return duration > 0.0f ? (std::min)(elapsed / duration, 1.0f) : 1.0f; }
        static bool Contains(const std::vector<Scene>& scenes, uint32_t id)
        {
            return std::any_of(scenes.begin(), scenes.end(), [id](const Scene& s) { return s.Settings.Id == id; });
        }

        static void FadeTo(Pushed& mood, float weight, float fade)
        {
            mood.From = mood.Weight;
            mood.To = weight;
            mood.Elapsed = 0.0f;
            mood.Duration = fade > 0.0f ? fade : 0.0f;
            if (mood.Duration <= 0.0f)
                mood.Weight = weight;
        }

        SceneRenderSettings WithId(SceneRenderSettings scene)
        {
            if (scene.Id == 0)
                scene.Id = ReserveSceneId();
            return scene;
        }

        void Erase(uint32_t moduleId)
        {
            _scenes.erase(std::remove_if(_scenes.begin(), _scenes.end(), [moduleId](const Scene& s) { return s.ModuleId == moduleId; }), _scenes.end());
        }

        // Override beats Retain Current, then the higher Priority. Between equals the Override scene requested last wins,
        // but the Retain Current scene that was there first.
        static bool Beats(const SceneRenderSettings& a, const SceneRenderSettings& b)
        {
            const bool retainA = a.Behavior == SceneBehavior::RetainCurrent, retainB = b.Behavior == SceneBehavior::RetainCurrent;
            if (retainA != retainB)
                return retainB;
            if (a.Priority != b.Priority)
                return a.Priority > b.Priority;
            return retainA ? a.Id < b.Id : a.Id > b.Id;
        }

        const SceneRenderSettings* Winner() const
        {
            const SceneRenderSettings* best = nullptr;
            for (const Scene& scene : _scenes)
                if ((!IsZeroGuid(scene.Settings.Pipeline) || !IsZeroGuid(scene.Settings.Mood)) && (!best || Beats(scene.Settings, *best)))
                    best = &scene.Settings;
            return best;
        }

        // Puts the winner in use. It fades in when a scene was loaded or unloaded next to others; at once when it is the
        // first scene, when every scene was replaced, or when only settings were edited.
        void Reconcile(const std::vector<Scene>& before)
        {
            const SceneRenderSettings* winner = Winner();
            const SceneRenderSettings next = winner ? *winner : SceneRenderSettings{};
            if (next.Id == _current.Id)
            {
                _current = next;
                _looks.back().Mood = next.Mood;
                _looks.back().Scene = next.Id;
                return;
            }
            const bool arrived = next.Id != 0 && !Contains(before, next.Id);
            const bool left = _current.Id != 0 && !Contains(_scenes, _current.Id);
            const bool kept = _scenes.empty() || std::any_of(before.begin(), before.end(), [this](const Scene& s) { return Contains(_scenes, s.Settings.Id); });
            const float duration = before.empty() || !kept ? 0.0f : arrived ? next.BlendDuration : left ? _current.BlendDuration : 0.0f;
            _current = next;
            if (!(duration > 0.0f))
            {
                _looks.assign(1, Look{ next.Mood, next.Id });
                return;
            }
            _looks.push_back({ next.Mood, next.Id, 0.0f, duration, 0.0f });
            if (_looks.size() > MaxLooks)
            {
                _looks.erase(_looks.begin());
                _looks.front() = { _looks.front().Mood, _looks.front().Scene };
            }
        }

        std::vector<Scene> _scenes;
        SceneRenderSettings _current = {};
        std::vector<Look> _looks = { Look{} };
        std::vector<Pushed> _pushed;
        uint32_t _nextScene = 1;
        uint64_t _nextPushed = 1;
    };
}
