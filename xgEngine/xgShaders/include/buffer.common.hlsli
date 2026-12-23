// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The global raw buffer arrays, both indexed with rhi::Device::BufferIndex. Every storage buffer can be read through
// XGBuffers; compute shaders also read and write the ones created with BufferUsage::StorageWrite through XGRWBuffers,
// while the pass declares them as BufferAccess::StorageWrite. A shader uses one of the two for a buffer, never both.
#ifndef XG_BUFFER_COMMON_HLSLI
#define XG_BUFFER_COMMON_HLSLI

[[vk::binding(3, 0)]] ByteAddressBuffer XGBuffers[] : register(t0, space3);
[[vk::binding(3, 0)]] RWByteAddressBuffer XGRWBuffers[] : register(u0, space3);

#endif
