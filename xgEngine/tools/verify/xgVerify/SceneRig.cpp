// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "SceneRig.h"
#include <cstdio>
#include "xgLog.h"

namespace verify
{
    void SceneRig::LogLine(xg::MessageType type, const char* message)
    {
        if (type != xg::MessageType::Info)
            printf("  log: %s\n", message);
    }
}
