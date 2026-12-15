#pragma once
#include "xgSubsystemFactory.h"



namespace xg
{
    class SubsystemFactoryImpl : public SubsystemFactory
    {
    public:
        SubsystemFactoryImpl() = default;
        ~SubsystemFactoryImpl() override = default;

        void RegisterType(const char* typeName, TypeID subsystemType, SubsystemCreateFn creator) override;

        Subsystem* Create(const char* typeName,
            ActorRegistry& registry, uint32_t moduleID, TypeID* outSubsystemType) override;

    private:
        struct Entry
        {
            TypeID Type = 0;
            SubsystemCreateFn Creator = nullptr;
        };
        std::unordered_map<std::string, Entry> _creators;
    };
}
