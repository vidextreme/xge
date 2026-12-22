// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

// xgVerify - native tests for the engine's systems, one group per file.
//   xgVerify                 every group
//   xgVerify audio math      only those groups
//   xgVerify --list          the group names
//   xgVerify --golden        golden values shared with xgVerify.Managed

#include <algorithm>
#include <cstring>
#include <vector>
#include "Verify.h"

using namespace verify;

int main(int argc, char** argv)
{
    std::vector<VerifyGroup*> groups;
    for (VerifyGroup* group = VerifyGroup::_first; group; group = group->Next)
        groups.push_back(group);
    std::sort(groups.begin(), groups.end(), [](const VerifyGroup* a, const VerifyGroup* b) { return std::strcmp(a->Name, b->Name) < 0; });

    if (argc > 1 && std::strcmp(argv[1], "--list") == 0)
    {
        for (const VerifyGroup* group : groups)
            printf("%s\n", group->Name);
        return 0;
    }
    if (argc > 1 && std::strcmp(argv[1], "--golden") == 0)
    {
        for (const VerifyGroup* group : groups)
            if (group->PrintGolden)
                group->PrintGolden();
        return 0;
    }

    std::vector<VerifyGroup*> chosen;
    for (int i = 1; i < argc; ++i)
    {
        const auto it = std::find_if(groups.begin(), groups.end(), [&](const VerifyGroup* group) { return std::strcmp(group->Name, argv[i]) == 0; });
        if (it == groups.end())
        {
            printf("No group named %s (see --list)\n", argv[i]);
            return 2;
        }
        chosen.push_back(*it);
    }
    if (chosen.empty())
        chosen = groups;

    for (const VerifyGroup* group : chosen)
    {
        const Counts before = _counts;
        group->Run();
        printf("%s: %d checks, %d failures\n", group->Name, _counts.Checks - before.Checks, _counts.Failures - before.Failures);
        fflush(stdout);
    }
    printf("%d checks, %d failures\n", _counts.Checks, _counts.Failures);
    return _counts.Failures == 0 ? 0 : 1;
}
