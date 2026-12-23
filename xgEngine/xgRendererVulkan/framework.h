// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once

#include "xgBase.h"

#if XG_PLATFORM_WINDOWS
#define WIN32_LEAN_AND_MEAN             // Exclude rarely-used stuff from Windows headers
#include <windows.h>
#endif

// Vulkan through volk: the Vulkan loader is loaded at runtime, no import library
#include "volk.h"

// Public xgBase headers
#include "xgHandles.h"
#include "xgWindow.h"
#include "xgRenderer.h"
#include "xgSubsystem.h"
