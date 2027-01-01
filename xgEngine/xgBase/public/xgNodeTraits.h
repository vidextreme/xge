// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cstdint>
#include "xgBase.h"

namespace xg
{
    // What an actor is, one bit per trait. Every actor sets its own; children don't inherit them (InactiveInHierarchy is
    // worked out from the parents). Bits 0 to 7 belong to the engine, 8 to 31 to the project, which names them
    // (ProjectSettings/Traits.json).
    XG_ENUM(flags)
    enum class NodeTraits : uint32_t
    {
        None = 0,
        // The actor's own Active is off. Set it with SceneGraph::SetActive.
        Inactive = 1 << 0,
        // The actor or an ancestor is inactive. Worked out by the scene graph, never saved.
        InactiveInHierarchy = 1 << 1,
        // Reserved: the actor never moves. Nothing reads it yet.
        Static = 1 << 2,
        // The actor has a transform. Kept by the TransformSystem, never saved.
        HasTransform = 1 << 3,
        // Navmesh bakes skip the actor's own colliders.
        IgnoreNavigation = 1 << 4,
        // Reserved: the actor is the root of a prefab instance. Kept by the editor, never saved, off in a built game.
        Prefab = 1 << 5,
    };

    inline constexpr uint32_t ActorLayerCount = 32;
    inline constexpr uint32_t FirstProjectTrait = 8;
    // The traits SceneGraph::SetTraits changes: all but those the engine keeps (the two of Active and HasTransform).
    // Prefab is one of them so the editor can keep it; ActorTree.Settable leaves it out.
    inline constexpr uint32_t SettableTraits = ~(static_cast<uint32_t>(NodeTraits::Inactive) | static_cast<uint32_t>(NodeTraits::InactiveInHierarchy) | static_cast<uint32_t>(NodeTraits::HasTransform));

    constexpr bool HasAny(NodeTraits traits, NodeTraits mask)
    {
        return (static_cast<uint32_t>(traits) & static_cast<uint32_t>(mask)) != 0;
    }

    constexpr NodeTraits WithTraits(NodeTraits traits, NodeTraits mask, bool on)
    {
        const uint32_t bits = static_cast<uint32_t>(mask);
        return static_cast<NodeTraits>(on ? static_cast<uint32_t>(traits) | bits : static_cast<uint32_t>(traits) & ~bits);
    }
}
