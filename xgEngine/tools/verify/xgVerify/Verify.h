// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cstdio>

// Shared by every group of xgVerify. A group is one file: its checks and a VerifyGroup that names them.
namespace verify
{
    struct Counts
    {
        int Checks = 0;
        int Failures = 0;
    };
    inline Counts _counts;

    // Counts a check and prints it when it failed.
    inline bool Report(bool ok, const char* file, int line, const char* what)
    {
        ++_counts.Checks;
        if (!ok)
        {
            ++_counts.Failures;
            printf("FAIL %s:%d: %s\n", file, line, what);
        }
        return ok;
    }

    inline void ReportNear(double value, double expected, double eps, const char* file, int line, const char* what)
    {
        const double off = value - expected;
        if (!Report(off <= eps && -off <= eps, file, line, what))
            printf("     got %.9g, expected %.9g (eps %g)\n", value, expected, eps);
    }

    // Registers a group for the command line. PrintGolden is optional: it prints the group's golden values.
    struct VerifyGroup
    {
        VerifyGroup(const char* name, void (*run)(), void (*printGolden)() = nullptr)
            : Name(name), Run(run), PrintGolden(printGolden), Next(_first)
        {
            _first = this;
        }

        const char* Name;
        void (*Run)();
        void (*PrintGolden)();
        VerifyGroup* Next;

        inline static VerifyGroup* _first = nullptr;
    };
}

#define XG_CHECK(cond) verify::Report(static_cast<bool>(cond), __FILE__, __LINE__, #cond)
#define XG_CHECK_NEAR(a, b, eps) verify::ReportNear(static_cast<double>(a), static_cast<double>(b), static_cast<double>(eps), __FILE__, __LINE__, #a)
// A check named in words, for steps whose condition doesn't explain itself.
#define XG_VERIFY(what, cond) verify::Report(static_cast<bool>(cond), __FILE__, __LINE__, what)
