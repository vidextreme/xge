// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cstdint>
#include "xgBase.h"
#include "xgSubsystem.h"
#include "xgSceneNode.h"

namespace xg
{
    // Native component data: one tightly packed pool per data type (a blittable struct), keyed by ActorID.
    // Each actor has at most one element per type; Add is reference-counted so several components can share it.
    // Elements move when others are removed (swap-and-pop), so never keep a pointer or slot across Add/Remove.
    // Main thread only.
    using DataTypeID = uint32_t;

    enum class DataTypeFlags : uint32_t
    {
        None = 0,
        // Owned by an engine system (e.g. "xg.Transform"): scripts may read it, but writes go through that system.
        EngineOwned = 1u << 0,
        // Kept when the registering module unloads (script types survive hot reload); elements still go with their actors.
        Shared = 1u << 1,
        // The pool keeps every element in its active range, whatever the actor's active state (e.g. "xg.Transform", whose
        // world poses stay correct while an actor is inactive).
        IgnoresActive = 1u << 2,
    };

    // Key is copied by RegisterType ("Full.Type.Name, Assembly" for managed types). Size > 0, Align a power of two <= 64.
    // LayoutHash identifies the field layout; registering an existing key with the same size and hash returns that type.
    struct DataTypeDesc
    {
        const char* Key;
        uint32_t Size;
        uint32_t Align;
        uint64_t LayoutHash;
        DataTypeFlags Flags;
    };

    // Pool events, for systems that keep columns parallel to a pool. Added runs after the element exists, Removed before
    // the slot is reused, Moved after an element was copied from one slot to another. Any callback may be null.
    struct DataPoolListener
    {
        void (*Added)(void* user, ActorID actor, uint32_t slot);
        void (*Removed)(void* user, ActorID actor, uint32_t slot);
        void (*Moved)(void* user, ActorID actor, uint32_t from, uint32_t to);
        void* User;
        // Two elements traded slots (an actor's active state changed). Without it, the swap is reported as three Moved
        // events through the scratch slot one past the end.
        void (*Swapped)(void* user, uint32_t a, uint32_t b);
    };

    class ComponentDataRegistry : public Subsystem
    {
        XG_DECLARE_BASE_SUBSYSTEM(ComponentDataRegistry)

    public:
        virtual ~ComponentDataRegistry() = default;

        // Returns 0 for an invalid description, or when the key exists with another size, alignment or layout hash.
        virtual DataTypeID RegisterType(uint32_t moduleId, const DataTypeDesc* desc) = 0;
        virtual DataTypeID FindType(const char* key) const = 0;
        // Only the owning module can unregister. The pool and its elements are destroyed.
        virtual bool UnregisterType(uint32_t moduleId, DataTypeID type) = 0;
        // desc->Key points at the registry's copy and stays valid until the type is unregistered.
        virtual bool GetTypeDesc(DataTypeID type, DataTypeDesc* desc) const = 0;

        // Adds one reference to the actor's element, creating it zero-filled. Returns the element, or null.
        virtual void* Add(DataTypeID type, ActorID actor) = 0;
        // Drops one reference; removes the element at zero. Returns true when it was removed.
        virtual bool Release(DataTypeID type, ActorID actor) = 0;
        // Removes the element whatever its reference count. Returns false when there was none.
        virtual bool Remove(DataTypeID type, ActorID actor) = 0;
        // Removes the actor's element from every pool.
        virtual void RemoveActor(ActorID actor) = 0;

        // Null when the actor has no element. Valid until the next Add or Remove on that type.
        virtual void* Get(DataTypeID type, ActorID actor) = 0;
        // -1 when the actor has no element.
        virtual int32_t GetSlot(DataTypeID type, ActorID actor) const = 0;
        virtual uint32_t GetCount(DataTypeID type) const = 0;
        // The packed elements (stride = desc Size rounded up to Align) and their owners, slot order.
        virtual void* GetDense(DataTypeID type, const ActorID** owners, uint32_t* count) = 0;

        // Every change stamps the element with the next global version. Writers that bypass the registry call MarkChanged.
        virtual uint64_t GetCurrentVersion() const = 0;
        virtual uint64_t GetVersion(DataTypeID type, uint32_t slot) const = 0;
        virtual void MarkChanged(DataTypeID type, uint32_t slot) = 0;
        virtual void MarkAllChanged(DataTypeID type) = 0;
        // Writes up to capacity actors whose element changed after since; returns the total count.
        virtual int32_t CollectChanged(DataTypeID type, uint64_t since, ActorID* out, int32_t capacity) const = 0;

        virtual bool AddListener(DataTypeID type, const DataPoolListener* listener) = 0;
        virtual void RemoveListener(DataTypeID type, const DataPoolListener* listener) = 0;

        // Unregisters the module's types. The engine calls it after the module's Shutdown.
        virtual void ReleaseModule(uint32_t moduleId) = 0;

        // Like RegisterType, with a field layout "name:type:offset:size;..." (type is any stable name). When the key exists
        // with another layout and both layouts are known, the pool is migrated in place: the type id and slot order stay,
        // fields matched by name, type and size are copied, others are zero-filled (reported once).
        virtual DataTypeID RegisterTypeWithLayout(uint32_t moduleId, const DataTypeDesc* desc, const char* layout) = 0;

        // One module updates a type's elements. Claim returns true for the claiming module (or when it already holds it).
        virtual bool ClaimUpdater(DataTypeID type, uint32_t moduleId) = 0;
        virtual void ReleaseUpdater(DataTypeID type, uint32_t moduleId) = 0;

        // Writes up to capacity registered type ids and returns the total count.
        virtual int32_t CopyTypes(DataTypeID* out, int32_t capacity) const = 0;

        // For each element of type (slot order), writes the slot of the same actor's element of other, or -1. Returns count.
        virtual int32_t Join(DataTypeID type, DataTypeID other, int32_t* outSlots, int32_t capacity) const = 0;

        // Active actors. Every pool keeps the elements of active actors in its first GetActiveCount slots (pools of
        // IgnoresActive types keep all of them there); an actor's elements cross that boundary when it turns on or off,
        // reported to listeners as Swapped. Systems that update a type walk GetDenseActive; GetDense still has everything.
        // The scene graph calls SetActorActive when an actor's active-in-hierarchy state changes.
        virtual void SetActorActive(ActorID actor, bool active) = 0;
        virtual bool IsActorActive(ActorID actor) const = 0;
        virtual uint32_t GetActiveCount(DataTypeID type) const = 0;
        virtual void* GetDenseActive(DataTypeID type, const ActorID** owners, uint32_t* count) = 0;

        // For the one system that draws or simulates a type: which elements may have changed. An element is touched when it's
        // added, turned on or off, marked changed, or handed out for writing (Get, GetDense, GetDenseActive), even if it is
        // only read then. TakeTouched writes up to capacity touched slots in order, clears them and returns how many it wrote.
        virtual uint32_t TakeTouched(DataTypeID type, uint32_t* outSlots, uint32_t capacity) = 0;
        // GetDense for reading, which touches nothing. activeCount as GetActiveCount.
        virtual const void* PeekDense(DataTypeID type, const ActorID** owners, uint32_t* count, uint32_t* activeCount) const = 0;
    };

    inline uint32_t DataStride(uint32_t size, uint32_t align)
    {
        return align ? (size + align - 1) / align * align : size;
    }
}
