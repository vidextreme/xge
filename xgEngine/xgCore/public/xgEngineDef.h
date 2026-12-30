// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include "xgBase.h"
#include "xgTypeRegistry.h"
#include "xgEngineDef.generated.h"

namespace xg
{
    XG_SERIALIZABLE()
    struct EngineConfig
    {
        XG_DECLARE_TYPE_NAME(EngineConfig);

        XG_FIELD()
        const char* RendererModule = nullptr;

        XG_FIELD()
        bool EditorUI = true;

        XG_FIELD()
        bool EditorMultiViewport = true;

        // Game project folder to open (xge.exe --project <path> or gameconfig "ProjectPath"); empty for none.
        XG_FIELD()
        const char* ProjectPath = nullptr;

        // Set by xge.exe --new-project <path>: the editor creates the project there, then opens it.
        XG_FIELD()
        const char* NewProjectPath = nullptr;

        // Build the project's scripts when it opens and they are stale (xge.exe --no-script-build or gameconfig false to skip).
        XG_FIELD()
        bool ProjectAutoBuild = true;

        // Main window title and initial client size.
        XG_FIELD()
        const char* WindowTitle = nullptr;

        XG_FIELD()
        int WindowWidth = 1280;

        XG_FIELD()
        int WindowHeight = 720;

        // Show the startup splash while modules load (xge.exe --no-splash or gameconfig false to skip).
        XG_FIELD()
        bool Splash = true;

        // A folder of generated data (a project's Library/Data) mounted as a resource source; relative to the config file.
        // The player gets its project's this way.
        XG_FIELD()
        const char* DataPath = nullptr;

        // The default render pipeline (RenderPipelineSlot::Default) by asset GUID; empty runs the engine's forward.xgp.
        XG_FIELD()
        const char* RenderPipeline = nullptr;

        // The default mood (.xcl) by asset GUID; empty = none.
        XG_FIELD()
        const char* RenderMood = nullptr;

        // The render quality tier: low, medium or high (empty keeps the renderer's).
        XG_FIELD()
        const char* RenderTier = nullptr;

        // The resolution the 3D views draw at, relative to their size (0.25 to 1). 0 leaves it to the renderer: half
        // without a GPU, full with one.
        XG_FIELD()
        float RenderScale = 0.0f;

        // The edge in texels of the texture that holds the shadow maps of point and spot lights: 2048 (16 MB) or 4096
        // (64 MB); 0 turns their shadows off.
        XG_FIELD()
        int LightShadowAtlas = 4096;

        // The width in texels of the texture the sun's shadow cascades share, one per view: 1024 (4 MB), 2048 (16 MB) or
        // 4096 (64 MB).
        XG_FIELD()
        int ShadowResolution = 2048;

        // How the shadows of lights with a size are smoothed (xg::SoftShadows): 0 by quality tier, 1 off, 2 and 3 PCSS with 8 and 16
        // taps, 4 and 5 O-PCF with 8 and 16 taps.
        XG_FIELD()
        int SoftShadows = 0;

        // How the edges in the 3D views are smoothed (xg::AntiAliasing): 0 by quality tier, 1 off, 2 FXAA, 3 SMAA.
        XG_FIELD()
        int AntiAliasing = 0;

        // Draw with the processor when there's no graphics card: Windows' software renderer for DX12, an installed CPU
        // driver for Vulkan. Without it the renderer, and so xge, doesn't start there.
        XG_FIELD()
        bool SoftwareRendering = true;

        // Editor panel to open and focus after startup (by panel title, e.g. "Modules"); empty for none.
        XG_FIELD()
        const char* FocusPanel = nullptr;

        // Editor panel shown alone in the main window (by panel title, e.g. "Modules"): no editor shell, the hub's
        // window frame and only that panel, filling the window. Empty for the full editor.
        XG_FIELD()
        const char* StandalonePanel = nullptr;

        // Set by xge.exe: the absolute path of the config file it loaded (empty without one).
        XG_FIELD(hide)
        const char* ConfigPath = nullptr;

        // Physics backend module (e.g. "xgPhysicsJolt"); empty runs without physics simulation.
        XG_FIELD()
        const char* PhysicsModule = nullptr;

        // Audio backend module (e.g. "xgAudioMiniaudio"); empty runs silent.
        XG_FIELD()
        const char* AudioModule = nullptr;

        // Navigation backend module (e.g. "xgNavigationRecast"); empty runs without navmeshes.
        XG_FIELD()
        const char* NavigationModule = nullptr;

        // Fixed steps per second for OnFixedUpdate and physics, and the most run in one frame (time beyond is dropped).
        XG_FIELD()
        int FixedUpdateHz = 60;

        XG_FIELD()
        int MaxFixedSteps = 4;

        // Threads of the job system; 0 = one less than the processor has.
        XG_FIELD()
        int32_t JobWorkers = 0;

        // Set by xge.exe from the data folder's GameSettings.xgs: the scene asset (GUID text) the game module opens first.
        XG_FIELD(hide)
        const char* StartScene = nullptr;

        // Set by xge.exe with a GameSettings.xgs (the player): the main window shows the main scene camera full size.
        XG_FIELD(hide)
        bool PlayerView = false;

        // Set by xge.exe --build-game <folder>: the editor builds the project into that folder as a game, then quits.
        XG_FIELD(hide)
        const char* BuildGamePath = nullptr;

        // Set by xge.exe --build-game: build a game and quit. Without BuildGamePath it goes into the build profile's folder.
        XG_FIELD(hide)
        bool BuildGame = false;

        // Set by xge.exe --build-profile <name>: the build profile to build; the active one without it.
        XG_FIELD(hide)
        const char* BuildProfile = nullptr;
    };

    // One entry of gameconfig.json "ScriptModules" (each entry may have nested "Children" loaded under it).
    XG_SERIALIZABLE()
    struct ScriptModuleDesc
    {
        XG_DECLARE_TYPE_NAME(ScriptModuleDesc);

        XG_FIELD()
        const char* Id = nullptr;

        XG_FIELD()
        const char* Path = nullptr;

        // Script host group (modules in one group share a host, e.g. one CoreCLR runtime).
        XG_FIELD()
        const char* Group = nullptr;

        // The group of the Dispatch Graph the module's own Update runs in; a name that is no group leaves it in the
        // Modules stage.
        XG_FIELD()
        const char* DispatchGroup = nullptr;

        // Start paused (its subtree's updates and actors held, see ScriptEngine::SetModulePaused).
        XG_FIELD()
        bool Paused = false;
    };
}