#pragma once
// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include "xgSubsystem.h"

namespace xg
{
    class ActorRegistry;
	class ScriptEngine;

    using SubsystemCreateFn = Subsystem* (*)(ActorRegistry&, uint32_t moduleID);

    //
    // SubsystemFactory (stable ABI)
    //
    // Users and engine can register Subsystem types by name.
    // ScriptEngine can request new Subsystems by type name.
    //
    class SubsystemFactory : public Subsystem
    {
        XG_DECLARE_BASE_SUBSYSTEM(SubsystemFactory)

    public:
        virtual ~SubsystemFactory() = default;

        // Register a subsystem type by name; subsystemType is the interface id it is registered under (T::SuperTypeID)
        virtual void RegisterType(const char* typeName, TypeID subsystemType, SubsystemCreateFn creator) = 0;

        // Create a subsystem by name; outSubsystemType receives the interface id it was registered with
        virtual Subsystem* Create(const char* typeName,
            ActorRegistry& registry,
            uint32_t moduleID,
            TypeID* outSubsystemType) = 0;

        template<typename T>
        void Register(const char* typeName, SubsystemCreateFn creator)
        {
            RegisterType(typeName, T::SuperTypeID, creator);
        }
    };
}
