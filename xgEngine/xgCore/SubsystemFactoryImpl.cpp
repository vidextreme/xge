#include "pch.h"
#include "SubsystemFactoryImpl.h"

namespace xg
{
    void SubsystemFactoryImpl::RegisterType(const char* typeName, TypeID subsystemType, SubsystemCreateFn creator)
    {
        _creators[typeName] = { subsystemType, creator };
    }

    Subsystem* SubsystemFactoryImpl::Create(
        const char* typeName,
        ActorRegistry& registry,
        uint32_t moduleID,
        TypeID* outSubsystemType)
    {
        if (outSubsystemType)
            *outSubsystemType = 0;

        auto it = _creators.find(typeName);
        if (it == _creators.end() || !it->second.Creator)
            return nullptr;

        Subsystem* subsystem = it->second.Creator(registry, moduleID);
        if (subsystem && outSubsystemType)
            *outSubsystemType = it->second.Type;
        return subsystem;
    }
}
