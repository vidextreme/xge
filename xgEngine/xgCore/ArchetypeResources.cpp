// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "ArchetypeResources.h"
#include <cstring>
#include "xgChunkFile.h"
#include "xgLog.h"

namespace xg
{
    namespace
    {
        constexpr uint32_t TagHeader = MakeChunkTag('O', 'B', 'H', 'D');
        constexpr uint32_t TagNodes = MakeChunkTag('O', 'B', 'N', 'D');
        constexpr uint32_t TagParts = MakeChunkTag('O', 'B', 'M', 'S');
        constexpr uint32_t TagNames = MakeChunkTag('O', 'B', 'N', 'M');
        constexpr uint32_t TagComponents = MakeChunkTag('O', 'B', 'C', 'P');
        constexpr uint32_t TagPhysics = MakeChunkTag('O', 'B', 'P', 'H');
        constexpr uint32_t LayoutVersion = 2;
        constexpr uint32_t PhysicsLayoutVersion = 1;
        constexpr uint64_t BodyRecordSize = 16;
        constexpr uint64_t ColliderRecordSize = 112;
        constexpr uint64_t JointRecordSize = 152;
        constexpr uint64_t NodeRecordSize = 184;
        constexpr uint64_t PartRecordSize = 56;

        struct ArchetypeContext
        {
            ResourceSystem* Resources = nullptr;
        };

        ArchetypeContext _context;

        uint32_t ReadU32(const uint8_t* data, uint64_t offset)
        {
            uint32_t value;
            std::memcpy(&value, data + offset, sizeof(value));
            return value;
        }

        ResourceGUID ReadGuid(const uint8_t* data, uint64_t offset)
        {
            ResourceGUID guid;
            std::memcpy(&guid, data + offset, sizeof(guid));
            return guid;
        }

        // Reads 32-bit values one after the other; the caller has checked the size.
        struct Reader
        {
            const uint8_t* At;

            template<typename T>
            void Take(T& value)
            {
                static_assert(sizeof(T) % 4 == 0);
                std::memcpy(&value, At, sizeof(T));
                At += sizeof(T);
            }

            template<typename T>
            T Take()
            {
                T value;
                Take(value);
                return value;
            }
        };

        bool ReadPhysics(const uint8_t* data, uint64_t size, size_t nodeCount, ArchetypePhysics& physics)
        {
            if (size < 16)
                return false;
            Reader reader{ data };
            const uint32_t version = reader.Take<uint32_t>();
            const uint64_t bodyCount = reader.Take<uint32_t>();
            const uint64_t colliderCount = reader.Take<uint32_t>();
            const uint64_t jointCount = reader.Take<uint32_t>();
            if (version != PhysicsLayoutVersion
                || size < 16 + bodyCount * BodyRecordSize + colliderCount * ColliderRecordSize + jointCount * JointRecordSize + nodeCount * 4)
                return false;
            const auto isNode = [&](int32_t node) { return node >= 0 && static_cast<size_t>(node) < nodeCount; };
            const auto isBody = [&](int32_t body) { return body >= 0 && static_cast<uint64_t>(body) < bodyCount; };
            physics.Bodies.resize(bodyCount);
            for (ArchetypeBody& body : physics.Bodies)
            {
                reader.Take(body.Motion);
                reader.Take(body.Layer);
                reader.Take(body.Node);
                body.MovesActor = (reader.Take<uint32_t>() & 1u) != 0;
                if (!isNode(body.Node))
                    return false;
            }
            physics.Colliders.resize(colliderCount);
            for (ArchetypeCollider& collider : physics.Colliders)
            {
                reader.Take(collider.Body);
                reader.Take(collider.Node);
                reader.Take(collider.Shape);
                collider.Trigger = (reader.Take<uint32_t>() & 1u) != 0;
                reader.Take(collider.Size);
                reader.Take(collider.Radius);
                reader.Take(collider.Height);
                reader.Take(collider.Center);
                reader.Take(collider.Rotation);
                reader.Take(collider.Mass);
                reader.Take(collider.Mesh);
                reader.Take(collider.MeshItem);
                reader.Take(collider.Material);
                if (!isNode(collider.Node) || !isBody(collider.Body))
                    return false;
            }
            physics.Joints.resize(jointCount);
            for (ArchetypeJoint& joint : physics.Joints)
            {
                reader.Take(joint.Type);
                reader.Take(joint.BodyA);
                reader.Take(joint.BodyB);
                reader.Take(joint.Node);
                const uint32_t flags = reader.Take<uint32_t>();
                joint.Limits = (flags & 1u) != 0;
                joint.CollideWithParent = (flags & 2u) != 0;
                joint.Spring = (flags & 4u) != 0;
                reader.Take(joint.Axis);
                reader.Take(joint.Motor);
                reader.Take(joint.Anchor);
                reader.Take(joint.Min);
                reader.Take(joint.Max);
                reader.Take(joint.Target);
                reader.Take(joint.MaxForce);
                reader.Take(joint.Friction);
                reader.Take(joint.BreakForce);
                reader.Take(joint.Frequency);
                reader.Take(joint.Damping);
                reader.Take(joint.Swing);
                reader.Take(joint.Modes);
                reader.Take(joint.AxisMin);
                reader.Take(joint.AxisMax);
                reader.Take<uint32_t>();
                if (!isNode(joint.Node) || !isBody(joint.BodyB) || (joint.BodyA != -1 && !isBody(joint.BodyA)))
                    return false;
            }
            physics.Follows.resize(nodeCount);
            for (int32_t& follows : physics.Follows)
            {
                reader.Take(follows);
                if (follows != -1 && !isBody(follows))
                    return false;
            }
            return true;
        }

        bool ReadObject(const uint8_t* data, uint64_t size, ArchetypeResourceData& object)
        {
            uint64_t cursor = sizeof(ChunkFileHeader);
            while (cursor < size)
            {
                ChunkView item;
                if (!chunkfile::ReadChunk(data, size, cursor, item))
                    return false;
                if (item.Type != ChunkTagItem)
                    continue;
                ChunkView header = {};
                ChunkView nodes = {};
                ChunkView parts = {};
                ChunkView names = {};
                ChunkView components = {};
                ChunkView physics = {};
                uint64_t inner = item.Offset + sizeof(ResourceGUID);
                const uint64_t end = item.Offset + item.Size;
                while (inner < end)
                {
                    ChunkView child;
                    if (!chunkfile::ReadChunk(data, end, inner, child))
                        return false;
                    if (child.Type == TagHeader)
                        header = child;
                    else if (child.Type == TagNodes)
                        nodes = child;
                    else if (child.Type == TagParts)
                        parts = child;
                    else if (child.Type == TagNames)
                        names = child;
                    else if (child.Type == TagComponents)
                        components = child;
                    else if (child.Type == TagPhysics)
                        physics = child;
                }
                if (header.Size < 16 || ReadU32(data, header.Offset) != LayoutVersion)
                    return false;
                const uint32_t nodeCount = ReadU32(data, header.Offset + 4);
                const uint32_t partCount = ReadU32(data, header.Offset + 8);
                if (nodes.Size < nodeCount * NodeRecordSize || parts.Size < partCount * PartRecordSize)
                    return false;
                object.Nodes.resize(nodeCount);
                for (uint32_t i = 0; i < nodeCount; ++i)
                {
                    const uint64_t at = nodes.Offset + i * NodeRecordSize;
                    ArchetypeNode& node = object.Nodes[i];
                    node.Id = ReadGuid(data, at);
                    node.Parent = static_cast<int32_t>(ReadU32(data, at + 16));
                    node.Kind = static_cast<ArchetypeNodeKind>(ReadU32(data, at + 20));
                    node.Expose = static_cast<ArchetypeNodeExpose>(ReadU32(data, at + 24));
                    const uint32_t nameOffset = ReadU32(data, at + 28);
                    node.NameHash = ReadU32(data, at + 32);
                    std::memcpy(node.Baked, data + at + 80, sizeof(node.Baked));
                    node.ActorParent = static_cast<int32_t>(ReadU32(data, at + 36));
                    std::memcpy(&node.ActorPose, data + at + 144, sizeof(TransformData));
                    if (node.ActorParent >= static_cast<int32_t>(i))
                        return false;
                    if (node.Parent >= static_cast<int32_t>(i))
                        return false;
                    if (nameOffset < names.Size)
                    {
                        const char* text = reinterpret_cast<const char*>(data + names.Offset + nameOffset);
                        node.Name.assign(text, strnlen(text, static_cast<size_t>(names.Size - nameOffset)));
                    }
                }
                object.Parts.resize(partCount);
                for (uint32_t i = 0; i < partCount; ++i)
                {
                    const uint64_t at = parts.Offset + i * PartRecordSize;
                    ArchetypePart& part = object.Parts[i];
                    part.Node = static_cast<int32_t>(ReadU32(data, at));
                    part.Model = ReadGuid(data, at + 8);
                    part.Submesh = ReadGuid(data, at + 24);
                    part.Material = ReadGuid(data, at + 40);
                    if (part.Node < 0 || part.Node >= static_cast<int32_t>(nodeCount))
                        return false;
                }
                uint64_t cursor = 0;
                while (cursor + 8 <= components.Size)
                {
                    const uint32_t node = ReadU32(data, components.Offset + cursor);
                    const uint32_t length = ReadU32(data, components.Offset + cursor + 4);
                    if (node >= nodeCount || cursor + 8 + length > components.Size)
                        return false;
                    object.Nodes[node].Components.assign(reinterpret_cast<const char*>(data + components.Offset + cursor + 8), length);
                    cursor += 8 + ((static_cast<uint64_t>(length) + 3) & ~3ull);
                }
                return physics.Size == 0 || ReadPhysics(data + physics.Offset, physics.Size, nodeCount, object.Physics);
            }
            return false;
        }

        bool LoadObject(const ResourceID* id, void* user, void** outData)
        {
            auto* context = static_cast<ArchetypeContext*>(user);
            char text[ResourceIDTextCapacity] = {};
            FormatResourceID(id, text, ResourceIDTextCapacity);
            ResourceBlob blob = {};
            auto* object = new ArchetypeResourceData();
            bool valid = context->Resources->ReadFile(&id->File, "xdo", &blob);
            if (valid)
                valid = ReadArchetype(blob.Data, blob.Size, *object);
            context->Resources->FreeBlob(&blob);
            if (!valid)
            {
                xg::Log(xg::MessageType::Warning, "[Archetypes] %s: no valid .xdo in the resource sources", text);
                delete object;
                return false;
            }
            *outData = object;
            return true;
        }

        void UnloadObject(void* data, void*)
        {
            delete static_cast<ArchetypeResourceData*>(data);
        }
    }

    bool ReadArchetype(const void* data, uint64_t size, ArchetypeResourceData& object)
    {
        return ValidateChunkFile(data, size) == ChunkFileStatus::Valid && ReadObject(static_cast<const uint8_t*>(data), size, object);
    }

    ResourceTypeID RegisterArchetypeResources(ResourceSystem& resources, uint32_t moduleId)
    {
        _context.Resources = &resources;
        const ResourceTypeDesc desc{ ArchetypeResourceType, &LoadObject, &UnloadObject, &_context, nullptr, ResourceTypeFlags::Async };
        return resources.RegisterType(moduleId, &desc);
    }

    uint32_t HashObjectName(const char* name)
    {
        uint32_t hash = 2166136261u;
        for (const char* c = name; c && *c; ++c)
        {
            hash ^= static_cast<uint8_t>(*c);
            hash *= 16777619u;
        }
        return hash;
    }
}
