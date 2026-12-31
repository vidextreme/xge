// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "xgBase.h"
#ifndef _WIN32
#include <time.h>
#endif

namespace
{
#ifdef _WIN32
    double Milliseconds(const FILETIME& kernel, const FILETIME& user)
    {
        const auto ticks = [](const FILETIME& time) { return (static_cast<unsigned long long>(time.dwHighDateTime) << 32) | time.dwLowDateTime; };
        return static_cast<double>(ticks(kernel) + ticks(user)) * 1e-4;
    }
#else
    bool Milliseconds(clockid_t clock, double* ms)
    {
        timespec time = {};
        if (clock_gettime(clock, &time) != 0)
            return false;
        *ms = static_cast<double>(time.tv_sec) * 1e3 + static_cast<double>(time.tv_nsec) * 1e-6;
        return true;
    }
#endif
}

// How long all threads of the process together, and the calling thread alone, have run so far. Waiting doesn't count.
XG_MODULE_EXPORT bool XG_EditorGetCpuTimes(double* processMs, double* threadMs)
{
    if (!processMs || !threadMs)
        return false;
#ifdef _WIN32
    FILETIME created, exited, kernel, user;
    if (!GetProcessTimes(GetCurrentProcess(), &created, &exited, &kernel, &user))
        return false;
    *processMs = Milliseconds(kernel, user);
    if (!GetThreadTimes(GetCurrentThread(), &created, &exited, &kernel, &user))
        return false;
    *threadMs = Milliseconds(kernel, user);
    return true;
#else
    return Milliseconds(CLOCK_PROCESS_CPUTIME_ID, processMs) && Milliseconds(CLOCK_THREAD_CPUTIME_ID, threadMs);
#endif
}
