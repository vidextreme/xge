// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cstdint>
#include "xgBase.h"

namespace xg
{

    XG_ENUM(inherit=byte)
    enum class MessageType
    {
        Info,
        Success,
        Warning,
        Critical,
        Error
    };

    using LogCallback = void (*)(MessageType type, const char* message);
    // Like LogCallback, with the id of the script module that wrote the line ("" when unknown).
    using ModuleLogCallback = void (*)(MessageType type, const char* moduleId, const char* message);

    class Logger
    {
    public:
        virtual void Write(int32_t type, const char* message) = 0;
        virtual void AddCallback(LogCallback cb) = 0;
        virtual void RemoveCallback(LogCallback cb) = 0;
        virtual void SetMinimumLevel(int32_t type) = 0;
        // moduleId may be null (unknown).
        virtual void WriteFrom(int32_t type, const char* moduleId, const char* message) = 0;
        virtual void AddModuleCallback(ModuleLogCallback cb) = 0;
        virtual void RemoveModuleCallback(ModuleLogCallback cb) = 0;

    protected:
        ~Logger() = default;
    };

    XG_API void SetLogger(Logger* logger);
    XG_API Logger* GetLogger();
    // Module id this binary's xg::Log lines are attributed to (each DLL has its own copy of xgBase). The string must
    // outlive the logging.
    XG_API void SetLogModule(const char* moduleId);

    XG_API void Log(MessageType _type, const char* _message, ...);
}
