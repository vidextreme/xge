// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "AcousticSolver.h"
#include "xgAudio.h"
#include "xgComponentData.h"
#include "xgHierarchyNode.h"
#include "xgSceneGraph.h"
#include <algorithm>
#include <cmath>
#include <cstring>

namespace xg
{
    namespace
    {
        constexpr int32_t MaxWalls = 32;
        // Stops short of the end, so the floor a source lies on isn't in its way.
        constexpr float EndGap = 0.02f;
        // A collider entered at once holds the listener.
        constexpr float InsideDistance = 1e-3f;
        constexpr float LowestHz = 200.0f;
        // Portals asked per trace, and the points in each.
        constexpr int PortalsAsked = 2;
        constexpr int PortalPoints = 4;
        // From this area on an opening lets everything through.
        constexpr float OpenArea = 4.0f;
        constexpr float ClearEnergy = 0.99f;

        float Dot3(const float* a, const float* b) { return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]; }

        float Distance3(const float* a, const float* b)
        {
            const float d[3] = { b[0] - a[0], b[1] - a[1], b[2] - a[2] };
            return std::sqrt(Dot3(d, d));
        }

        // Where the line from a to b passes the opening, moved into it. False when both are on the same side.
        bool Crossing(const AcousticPortal& portal, const float* a, const float* b, float* out)
        {
            const float normal[3] = { portal.Right[1] * portal.Up[2] - portal.Right[2] * portal.Up[1], portal.Right[2] * portal.Up[0] - portal.Right[0] * portal.Up[2],
                                      portal.Right[0] * portal.Up[1] - portal.Right[1] * portal.Up[0] };
            const float fromA[3] = { a[0] - portal.Center[0], a[1] - portal.Center[1], a[2] - portal.Center[2] };
            const float fromB[3] = { b[0] - portal.Center[0], b[1] - portal.Center[1], b[2] - portal.Center[2] };
            const float sideA = Dot3(fromA, normal);
            const float sideB = Dot3(fromB, normal);
            if (sideA * sideB >= 0.0f)
                return false;
            const float t = sideA / (sideA - sideB);
            const float at[3] = { fromA[0] + (fromB[0] - fromA[0]) * t, fromA[1] + (fromB[1] - fromA[1]) * t, fromA[2] + (fromB[2] - fromA[2]) * t };
            const float x = (std::clamp)(Dot3(at, portal.Right), -portal.HalfSize[0], portal.HalfSize[0]);
            const float y = (std::clamp)(Dot3(at, portal.Up), -portal.HalfSize[1], portal.HalfSize[1]);
            for (int c = 0; c < 3; ++c)
                out[c] = portal.Center[c] + portal.Right[c] * x + portal.Up[c] * y;
            return true;
        }

        ActorID ParentOf(SceneGraph* graph, ActorID actor)
        {
            SceneNode* node = graph && actor ? graph->GetNode(actor) : nullptr;
            const SceneNodeHierarchy* hierarchy = node ? node->Get<SceneNodeHierarchy>() : nullptr;
            return hierarchy && hierarchy->Parent ? hierarchy->Parent->Owner->Id : 0;
        }

        bool IsUnder(SceneGraph* graph, ActorID actor, const ActorID* roots)
        {
            for (ActorID at = actor; at; at = ParentOf(graph, at))
                if (at == roots[0] || at == roots[1])
                    return true;
            return false;
        }
    }

    ActorID AcousticSolver::BodyRoot(SceneGraph* graph, ActorID actor) const
    {
        const DataTypeID body = _physics->GetRigidBodyType();
        for (ActorID at = actor; _data && at; at = ParentOf(graph, at))
            if (_data->Get(body, at))
                return at;
        return actor;
    }

    int32_t AcousticSolver::Cast(SceneGraph* graph, const float* from, const float* to, const AcousticQuery& query, const ActorID* roots, float* energy)
    {
        energy[0] = energy[1] = energy[2] = 1.0f;
        const float direction[3] = { to[0] - from[0], to[1] - from[1], to[2] - from[2] };
        const float distance = std::sqrt(direction[0] * direction[0] + direction[1] * direction[1] + direction[2] * direction[2]) - EndGap;
        if (distance <= 0.0f)
            return 0;
        PhysicsHit hits[MaxWalls];
        const int32_t count = (std::min)(_physics->RayCastAll(from, direction, distance, query.LayerMask, hits, MaxWalls), MaxWalls);
        int32_t walls = 0;
        for (int32_t i = 0; i < count; ++i)
        {
            if (hits[i].Distance <= InsideDistance || IsUnder(graph, hits[i].Actor, roots))
                continue;
            ++walls;
            float through[3] = {};
            if (query.Transmission && !_physics->GetTransmission(hits[i].Actor, hits[i].Collider, through))
                std::memcpy(through, GenericTransmission, sizeof(through));
            for (int band = 0; band < 3; ++band)
                energy[band] *= through[band];
        }
        return walls;
    }

    void AcousticSolver::CastThrough(SceneGraph* graph, const float* point, const AcousticQuery& query, const ActorID* roots, float* energy)
    {
        energy[0] = energy[1] = energy[2] = 1.0f;
        PhysicsHit seen[MaxWalls];
        int32_t walls = 0;
        const float* ends[3] = { query.Listener, point, query.Source };
        for (int leg = 0; leg < 2; ++leg)
        {
            const float* from = ends[leg];
            const float* to = ends[leg + 1];
            const float direction[3] = { to[0] - from[0], to[1] - from[1], to[2] - from[2] };
            const float distance = Distance3(from, to) - (leg == 1 ? EndGap : 0.0f);
            if (distance <= 0.0f)
                continue;
            PhysicsHit hits[MaxWalls];
            const int32_t count = (std::min)(_physics->RayCastAll(from, direction, distance, query.LayerMask, hits, MaxWalls), MaxWalls);
            for (int32_t i = 0; i < count && walls < MaxWalls; ++i)
            {
                if ((leg == 0 && hits[i].Distance <= InsideDistance) || IsUnder(graph, hits[i].Actor, roots))
                    continue;
                if (std::any_of(seen, seen + walls, [&](const PhysicsHit& hit) { return hit.Actor == hits[i].Actor && hit.Collider == hits[i].Collider; }))
                    continue;
                seen[walls++] = hits[i];
                float through[3] = {};
                if (query.Transmission && !_physics->GetTransmission(hits[i].Actor, hits[i].Collider, through))
                    std::memcpy(through, GenericTransmission, sizeof(through));
                for (int band = 0; band < 3; ++band)
                    energy[band] *= through[band];
            }
        }
    }

    int32_t AcousticSolver::TracePortals(SceneGraph* graph, const AcousticQuery& query, const ActorID* roots, const std::vector<AcousticPortal>& portals, AcousticTrace& out)
    {
        struct Candidate
        {
            const AcousticPortal* Portal = nullptr;
            float Point[3] = {};
            float Level = 0.0f;
        };
        Candidate best[PortalsAsked] = {};
        for (const AcousticPortal& portal : portals)
        {
            Candidate candidate = { &portal };
            if (!Crossing(portal, query.Listener, query.Source, candidate.Point))
                continue;
            const float size = std::sqrt((std::min)(4.0f * portal.HalfSize[0] * portal.HalfSize[1] / OpenArea, 1.0f));
            const float way = Distance3(query.Listener, candidate.Point) + Distance3(candidate.Point, query.Source);
            candidate.Level = portal.Strength * size * AudioDistanceGain(way, query.MinDistance, query.MaxDistance);
            for (Candidate& place : best)
                if (candidate.Level > place.Level)
                    std::swap(candidate, place);
        }
        int32_t rays = 0;
        float heard = 0.0f;
        for (const Candidate& candidate : best)
        {
            if (!candidate.Portal)
                break;
            const AcousticPortal& portal = *candidate.Portal;
            float energy[3] = {};
            for (int i = 0; i < PortalPoints; ++i)
            {
                const float x = portal.HalfSize[0] * ((i & 1) ? 0.5f : -0.5f);
                const float y = portal.HalfSize[1] * ((i & 2) ? 0.5f : -0.5f);
                const float point[3] = { portal.Center[0] + portal.Right[0] * x + portal.Up[0] * y, portal.Center[1] + portal.Right[1] * x + portal.Up[1] * y,
                                         portal.Center[2] + portal.Right[2] * x + portal.Up[2] * y };
                float through[3];
                CastThrough(graph, point, query, roots, through);
                for (int band = 0; band < 3; ++band)
                    energy[band] += through[band] / static_cast<float>(PortalPoints);
            }
            rays += 2 * PortalPoints;
            const float level = candidate.Level * std::sqrt(energy[0]);
            if (level <= heard)
                continue;
            heard = level;
            const float share = portal.Strength * portal.Strength * (std::min)(4.0f * portal.HalfSize[0] * portal.HalfSize[1] / OpenArea, 1.0f);
            out.Portal = portal.Actor;
            std::memcpy(out.PortalPoint, candidate.Point, sizeof(out.PortalPoint));
            for (int band = 0; band < 3; ++band)
                out.PortalEnergy[band] = energy[band] * share;
        }
        return rays;
    }

    int32_t AcousticSolver::Trace(SceneGraph* graph, const AcousticQuery& query, const std::vector<AcousticPortal>& portals, AcousticTrace& out)
    {
        out = {};
        std::memcpy(out.Listener, query.Listener, sizeof(out.Listener));
        if (!IsAvailable())
            return 0;
        const ActorID roots[2] = { BodyRoot(graph, query.ListenerActor), BodyRoot(graph, query.SourceActor) };
        std::memcpy(out.RayEnds[0], query.Source, sizeof(out.RayEnds[0]));
        out.Walls = Cast(graph, query.Listener, query.Source, query, roots, out.RayEnergy[0]);
        out.RayCount = 1;

        const float to[3] = { query.Source[0] - query.Listener[0], query.Source[1] - query.Listener[1], query.Source[2] - query.Listener[2] };
        const float distance = std::sqrt(to[0] * to[0] + to[1] * to[1] + to[2] * to[2]);
        if (query.SourceRadius > 0.0f && distance > 1e-3f)
        {
            const float flat = std::sqrt(to[0] * to[0] + to[2] * to[2]);
            const float side[3] = { flat > 1e-3f ? to[2] / flat : 1.0f, 0.0f, flat > 1e-3f ? -to[0] / flat : 0.0f };
            const float up[3] = { (to[1] * side[2] - to[2] * side[1]) / distance, (to[2] * side[0] - to[0] * side[2]) / distance,
                                  (to[0] * side[1] - to[1] * side[0]) / distance };
            for (int i = 1; i < AcousticTrace::MaxRays; ++i)
            {
                const float* axis = i <= 2 ? side : up;
                const float reach = (i & 1) ? query.SourceRadius : -query.SourceRadius;
                float point[3];
                for (int c = 0; c < 3; ++c)
                    point[c] = query.Source[c] + axis[c] * reach;
                float unused[3];
                if (Cast(graph, query.Source, point, query, roots, unused) > 0)
                    continue;
                std::memcpy(out.RayEnds[out.RayCount], point, sizeof(point));
                Cast(graph, query.Listener, point, query, roots, out.RayEnergy[out.RayCount]);
                ++out.RayCount;
            }
        }
        for (int band = 0; band < 3; ++band)
        {
            float sum = 0.0f;
            for (int32_t i = 0; i < out.RayCount; ++i)
                sum += out.RayEnergy[i][band];
            out.Energy[band] = sum / static_cast<float>(out.RayCount);
        }
        const int32_t rays = CostOf(query.SourceRadius);
        return out.Energy[0] < ClearEnergy && !portals.empty() ? rays + TracePortals(graph, query, roots, portals, out) : rays;
    }

    void AcousticSolver::ToFilter(const float* energy, float& gain, float& cutoffHz)
    {
        const float low = (std::clamp)(energy[0], 0.0f, 1.0f);
        const float high = (std::clamp)(energy[2], 0.0f, 1.0f);
        gain = std::sqrt(low);
        cutoffHz = low > 0.0f && high < low ? (std::max)(OpenHz * std::sqrt(high / low), LowestHz) : OpenHz;
    }
}
