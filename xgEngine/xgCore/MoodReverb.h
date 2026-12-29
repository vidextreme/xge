// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The reverb the moods of the stack give at a point: Wet and Decay together, with the same layers, priorities and weights
// as the visuals. No engine services, so the headless verify suite tests it directly.
#pragma once
#include <algorithm>
#include <cstdint>
#include <cstring>
#include <vector>
#include "xgComponentData.h"
#include "xgMoodZones.h"

namespace xg
{
    // The section of a mood the audio system reads.
    inline constexpr const char* ReverbSectionId = "xg.Reverb";

    // A mood's Audio part. Set: the mood overrides the reverb; Wet 0 then makes the place dry.
    struct MoodReverb
    {
        bool Set = false;
        float Wet = 0.4f;
        float Decay = 1.5f;

        // Takes an override of the section; false for one of another section.
        bool Read(const char* type, const char* setting, float value)
        {
            if (std::strcmp(type, ReverbSectionId) != 0)
                return false;
            if (std::strcmp(setting, "Wet") == 0)
                Wet = (std::clamp)(value, 0.0f, 1.0f);
            else if (std::strcmp(setting, "Decay") == 0)
                Decay = (std::clamp)(value, 0.1f, 20.0f);
            else
                return true;
            Set = true;
            return true;
        }
    };

    // One mood of the stack. Mood is zero for a mood made by a script and for a scene without one. Actor: a zone's; Id: the
    // scene's or the push handle.
    struct MoodEntry
    {
        SceneMoodZone Zone = {};
        ResourceGUID Mood = {};
        MoodReverb Reverb;
        ActorID Actor = 0;
        uint64_t Id = 0;
        // The id of a mood made by a script.
        uint64_t Script = 0;
    };

    struct ResolvedReverb
    {
        float Wet = 0.0f;
        // 0 while no mood has an echo there.
        float Decay = 0.0f;
        // The entry on top; null when no mood changes the reverb there.
        const MoodEntry* Top = nullptr;
    };

    // An echo that fades in or out keeps its own length: with one side dry the decay is the other's.
    inline void MixReverb(float& wet, float& decay, float toWet, float toDecay, float t)
    {
        if (wet <= 0.0f)
            decay = toWet > 0.0f || decay <= 0.0f ? toDecay : decay;
        else if (toWet > 0.0f)
            decay += (toDecay - decay) * t;
        wet += (toWet - wet) * t;
    }

    // entries: sorted by MoodZoneBefore.
    inline ResolvedReverb ResolveReverb(const std::vector<MoodEntry>& entries, const float* position)
    {
        ResolvedReverb result;
        for (size_t start = 0, end = 0; start < entries.size(); start = end)
        {
            const SceneMoodZone& first = entries[start].Zone;
            const bool looks = first.Layer == MoodLayer::Scene;
            end = start + 1;
            while (end < entries.size() && entries[end].Zone.Layer == first.Layer && (looks || entries[end].Zone.Priority == first.Priority))
                ++end;
            if (looks)
            {
                const ResolvedReverb under = result;
                bool any = false;
                for (size_t i = start; i < end; ++i)
                {
                    const MoodEntry& entry = entries[i];
                    const float t = (std::min)((std::max)(entry.Zone.Weight, 0.0f), 1.0f);
                    if (t <= 0.0f || (!entry.Reverb.Set && !any))
                        continue;
                    any = true;
                    MixReverb(result.Wet, result.Decay, entry.Reverb.Set ? entry.Reverb.Wet : under.Wet, entry.Reverb.Set ? entry.Reverb.Decay : under.Decay, t);
                    if (entry.Reverb.Set)
                        result.Top = &entry;
                    else if (t >= 1.0f)
                        result.Top = under.Top;
                }
                continue;
            }
            float total = 0.0f, wet = 0.0f, wetTotal = 0.0f, decay = 0.0f, dryDecay = 0.0f, open = 1.0f, heaviest = 0.0f;
            for (size_t i = start; i < end; ++i)
            {
                const MoodEntry& entry = entries[i];
                const float weight = entry.Reverb.Set ? MoodZoneWeight(entry.Zone, position) : 0.0f;
                if (weight <= 0.0f)
                    continue;
                total += weight;
                wet += entry.Reverb.Wet * weight;
                dryDecay += entry.Reverb.Decay * weight;
                if (entry.Reverb.Wet > 0.0f)
                {
                    wetTotal += weight;
                    decay += entry.Reverb.Decay * weight;
                }
                open *= 1.0f - weight;
                if (weight > heaviest)
                {
                    heaviest = weight;
                    result.Top = &entry;
                }
            }
            if (total > 0.0f)
                MixReverb(result.Wet, result.Decay, wet / total, wetTotal > 0.0f ? decay / wetTotal : dryDecay / total, 1.0f - open);
        }
        return result;
    }
}
