// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "AcousticSolver.h"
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

    void AcousticSolver::Trace(SceneGraph* graph, const AcousticQuery& query, AcousticTrace& out)
    {
        out = {};
        std::memcpy(out.Listener, query.Listener, sizeof(out.Listener));
        if (!IsAvailable())
            return;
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
    }

    void AcousticSolver::ToFilter(const float* energy, float& gain, float& cutoffHz)
    {
        const float low = (std::clamp)(energy[0], 0.0f, 1.0f);
        const float high = (std::clamp)(energy[2], 0.0f, 1.0f);
        gain = std::sqrt(low);
        cutoffHz = low > 0.0f && high < low ? (std::max)(OpenHz * std::sqrt(high / low), LowestHz) : OpenHz;
    }
}
