#pragma once
// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include <cstdint>

namespace xg
{
    class Renderer;

    //
    // Frame events (stable ABI): points in Engine::Run where a module drives its own systems.
    // New phases are appended at the end.
    //
    enum class FramePhase : uint32_t
    {
        FixedBegin = 0,      // once per frame, before the fixed steps
        FixedStep = 1,       // per fixed step, after the fixed actor updates; Simulate is 0 for a paused frame's sync step
        PreRender = 2,       // after the between-frames queue, before the player view and Renderer::Render
        PostRender = 3,      // after Renderer::Render
        RendererChanged = 4, // the engine dropped its renderer (ActiveRenderer null) or created a new one
        Input = 5,           // after the window's events and InputSystem::Update, before anything updates
        FixedEnd = 6,        // once per frame, after the fixed steps and before the After Physics groups
    };

    struct FrameEvent
    {
        FramePhase Phase;
        float Dt;
        uint32_t Simulate;
        uint32_t Reserved;
        Renderer* ActiveRenderer;
    };

    using FrameCallback = void (*)(void* user, const FrameEvent* event);
}
