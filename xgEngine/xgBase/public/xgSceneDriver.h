#pragma once
// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "xgSubsystem.h"
#include "xgFrameEvents.h"

namespace xg
{
    //
    // SceneDriver (stable ABI)
    //
    // Drives the scene subsystems registered on its module (transforms, archetypes, mesh renderers, lights, render
    // scene, physics) through the engine's frame events. The module that creates it forwards its frame callback here.
    // Shutdown detaches the render systems from the renderer, so register it after the systems it drives.
    //
    class SceneDriver : public Subsystem
    {
        XG_DECLARE_BASE_SUBSYSTEM(SceneDriver)

    public:
        virtual ~SceneDriver() = default;

        virtual void OnFrame(const FrameEvent* event) = 0;

        // Loads the physics backend module (empty or null unloads it).
        virtual bool SetPhysicsBackend(const char* path) = 0;

        // Loads the audio backend module (empty or null unloads it).
        virtual bool SetAudioBackend(const char* path) = 0;

        // Loads the navigation backend module (empty or null unloads it).
        virtual bool SetNavigationBackend(const char* path) = 0;

        // The actors whose mesh renderers or object drivers own these slots of the scene's draws (Renderer::UpdateSceneDraws); 0 for
        // a slot without one. Main thread only.
        virtual void GetDrawOwners(const uint32_t* slots, uint64_t* actors, uint32_t count) const = 0;
    };
}
