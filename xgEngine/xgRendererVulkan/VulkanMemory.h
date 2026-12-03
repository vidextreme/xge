// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// VMA over volk: no static Vulkan prototypes, functions fetched through the loader's entry points.
#pragma once
#include "volk.h"

#ifndef VMA_STATIC_VULKAN_FUNCTIONS
#define VMA_STATIC_VULKAN_FUNCTIONS 0
#endif
#ifndef VMA_DYNAMIC_VULKAN_FUNCTIONS
#define VMA_DYNAMIC_VULKAN_FUNCTIONS 1
#endif

#ifdef _MSC_VER
#pragma warning(push, 0)
#endif
#include "vk_mem_alloc.h"
#ifdef _MSC_VER
#pragma warning(pop)
#endif
