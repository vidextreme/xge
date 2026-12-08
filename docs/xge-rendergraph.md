# XGE Render Graph

> Status: current implementation (2026-12). Future design is listed at the end. See the [README](../README.md) for the overall status table.

Every frame xge draws goes through one render graph. Renderer features declare passes and the textures those passes read and write. A GPU-free compiler then orders the passes, culls the ones nothing uses, plans barriers and transient memory, and an executor records the result on DX12 or Vulkan. Game code, native modules and the editor add their own passes through one stable feature API. Pipeline assets arrange those features without code.

| Piece | State |
|---|---|
| Internal RHI over DX12 and Vulkan (bindless, 2 frames in flight, deferred destruction) | Working |
| Graph compiler (versioned resources, culling, barriers, compile cache) | Working, tested headless |
| Executor (transient pool, aliased heaps, render pass merging, parallel recording) | Working |
| Base pipelines `xg.Forward` and `xg.Deferred` (shadows, HDR, output transform) | Working |
| Render features from C++ and C# (slots, settings, raster and compute passes, history) | Working |
| No-code features (`xg.FullscreenPass`, `xg.DrawObjects`) | Working |
| Pipeline assets (`.xrp`), quality tiers, Pipeline Editor | Working |
| Setting profiles (`.xpp`) and volumes | Working |
| Render textures (`.xrt`), drawn only when read | Working, 2D RGBA8 sRGB |
| Frame panel (passes, GPU timings, resources, frame graph), view debug modes | Working |
| Async compute, GPU-driven geometry, ray tracing | Planned |

---

## Why a graph

Before the graph, each renderer drew its views in a fixed order and placed its own barriers. Adding a pass meant changing both backends, and memory for intermediate textures stayed allocated whether or not anything used it. The graph moves those decisions out of the passes:

- **Passes only declare.** A pass says what it reads and writes. The compiler works out the order, the resource states and the barriers. No feature code calls `ResourceBarrier` or `vkCmdPipelineBarrier2`. Only the executor and the upload paths record barriers.
- **Unused work disappears.** A pass whose output nothing reads is culled, along with the passes that only feed it. A render texture that nothing on screen samples isn't rendered, so its camera costs nothing.
- **Memory is planned per frame.** Transient textures live only between their first and last use, and textures whose lifetimes don't overlap share memory in placed heaps.
- **Written once.** Features are written against the internal RHI (`xgRenderGraph/rhi/xgRHI.h`), so DX12 and Vulkan get the same passes, and captures from both match.
- **Open to modules.** A module DLL or a C# script never sees graph internals or GPU objects. It registers a feature type with slots and settings through a C ABI, and the graph treats it like a built-in feature.

---

## Layers

```
xgCore (engine)                                   renderer DLL (xgRendererDX12 / xgRendererVulkan)
  TransformSystem, MeshRenderSystem,              ┌──────────── xgRenderGraph (static lib) ─────────────┐
  ArchetypeDriveSystem, LightSystem,              │ RendererCore   implements xg::Renderer               │
  RenderSceneSystem (cameras, environment,        │ features/      base passes, external (module) gaps   │
  volumes, pipelines)                             │ graph/         RenderGraph → compile → GraphExecutor │
        │  draws, lights, cameras, views          │ scene/         GpuScene (instance buffer)            │
        └────────────── xg::Renderer ───────────> │ rhi/           Device, CommandList, handles          │
                         (C types only)           └───────────────────────┬──────────────────────────────┘
  xgScriptNative  XG_Render* exports                          DX12Device  │  VulkanDevice
        ▲ LibraryImport                                       (D3D12MA)   │  (VMA, volk)
  xgSharedKit.Managed  RenderFeature, RenderPipeline, DebugDraw, Gizmos
```

| Layer | Where | What it does |
|---|---|---|
| RHI | `xgRenderGraph/rhi/xgRHI.h` | Generation-checked handles, deferred `Destroy*`, explicit texture and buffer states, placed textures, timestamps, pipeline cache. Implemented by `DX12Device` and `VulkanDevice`. |
| Graph | `graph/RenderGraph.*` | Builds the frame: imported and transient textures, passes with declared accesses, versioned resource refs. Compiles to an ordered pass list with a barrier plan, culls unused passes and caches compiles by structure hash. |
| Executor | `graph/GraphExecutor.*` | Allocates transients (aliased heaps, `TransientAliasing.*`), records barriers, merges render passes, writes GPU events and timestamps, splits recording into chunks for worker threads (`CommandStream.*`). |
| Pipeline | `graph/RenderPipeline.*` | An ordered list of features with a scope (before views, per view, after views), view kinds and a minimum tier. Features share data through frame and view blackboards (`Blackboard.h`). |
| Features | `features/ForwardFeatures.cpp`, `ExternalFeatures.*` | The base passes, and the gap features that run module features at fixed places. |
| Renderer | `RendererCore.*` | Implements `xg::Renderer` (textures, meshes, materials, render views, readback, stats) and runs one graph per frame. |

A frame, from `Engine::Run`: transforms update, then the archetype and mesh render systems extract draws, lights and cameras and hand them to the renderer, then `Renderer::Render` sets up every view's features, compiles the graph (or reuses a cached compile), executes it and presents.

---

## Views and base pipelines

Each render view (the Scene and Game panels, material and model previews, thumbnails, render textures) is a persistent target with its own chain of passes. The view's kind picks which features run in it:

| View kind | Used by |
|---|---|
| `Scene` | Scene panels |
| `Game` | The Game panel and the player: renders through the main `Camera` |
| `Preview` | Material, model, archetype and camera previews; they render their own render world |
| `Thumbnail` | Asset thumbnails |

A base pipeline is the fixed topology written in code. The current bases are `xg.Forward` and `xg.Deferred`:

```
xg.Forward                                xg.Deferred
  View.Shadow       sun shadow map          View.Shadow
  View.Clear                                View.Clear
  View.TestCube                             View.TestCube
  View.Lit                                  View.Lit
  View.Materials                            View.GBuffer          up to 4 targets
  View.Scene        lit surface draws       View.DeferredLighting
                                            View.Materials        forward-only shaders
                                            View.Scene            forward-only shaders
  ── gap AfterOpaque ──                     (same gaps and tail)
  ── gap BeforePost ──
  View.OutputTransform  HDR → sRGB (exposure, tonemap)
  ── gap AfterPost ──
  View.Grid
  View.DebugLines   DebugDraw and Gizmos lines
  ── gap Overlay ──
  UI                after all views, per window surface
```

- The view colour is a transient `RGBA16F` (HDR) until `View.OutputTransform`, which applies exposure and the tonemap curve from the scene's `SceneEnvironment` (Neutral, ACES, Reinhard or None) and encodes into the view's persistent sRGB output.
- A **gap** is a named place where module features run. Each gap has a format class: `AfterOpaque` and `BeforePost` see the HDR colour, `AfterPost` and `Overlay` see the sRGB colour.
- Base features are locked: a pipeline asset can't move, remove or turn them off, because later passes read what they write.
- The engine puts no look effects in a base. Bloom, colour grading and vignettes are user content (SampleGame has its own), added in gaps.

---

## Render features

A render feature **type** declares slots, settings and a setup function. Instances of a type are placed in a gap, either by code or by a pipeline asset. Setup runs when the view's graph is rebuilt, and adds passes through a builder; execute callbacks only encode commands.

### Slots

A slot is a texture the feature reads or writes, bound by name to an entry of the view:

| Binding | Meaning |
|---|---|
| `xg.View.Color` | The view's colour at that point (the default) |
| `xg.View.Depth` | The view's depth |
| `<entry>` | An entry a feature earlier in the frame published |
| `new:<entry>` | Publish a new entry that later features can bind |

Each slot has an access (`Read`, `Write`, `ReadWrite`), a format class (`Any`, `Color`, `Depth`, `HDR`, `LDR`) and can be optional. A slot whose class doesn't fit the gap is refused, and the Pipeline Editor shows the problem on the slot row.

### A feature in C#

From SampleGame (`Assets/Scripts/ColorAdjust.cs`). The public fields of the settings struct are the feature's settings; `[Setting]` gives a range and a display name, and the struct's constructor gives the defaults:

```csharp
public struct ColorAdjustSettings
{
    [Setting(Min = -10.0f, Max = 10.0f, DisplayName = "Post Exposure")]
    public float Exposure;

    [Setting(Min = -1.0f, Max = 1.0f)]
    public float Contrast;

    public Color ColorFilter;

    public ColorAdjustSettings() => ColorFilter = new Color(1.0f, 1.0f, 1.0f, 1.0f);
}

[RenderFeature("sample.ColorAdjust", DisplayName = "Color Adjustments", Default = RenderGap.AfterPost,
    Allowed = RenderGaps.BeforePost | RenderGaps.AfterPost, Icon = "Lighting", IconColor = "#E8B04A")]
public sealed class ColorAdjust : RenderFeature<ColorAdjustSettings>
{
    public static readonly PassShader Shader = new("3256c93d1946465cb518cd21d4b94652");

    [Slot(RenderSlotAccess.ReadWrite, Format = RenderFormatClass.Color)]
    public RenderSlot Target { get; private set; }

    protected override void Setup(RenderFeatureBuilder builder)
    {
        ColorAdjustSettings settings = Settings;
        ulong shader = Shader.Handle;
        if (shader == 0 || settings.IsIdentity)
            return;
        Vector4 parameters = new(settings.Exposure, settings.Contrast, settings.Saturation, 0.0f);
        Vector4 filter = new(settings.ColorFilter.r, settings.ColorFilter.g, settings.ColorFilter.b, 1.0f);
        builder.Set(Target, FullscreenPass.Add(builder, builder.Get(Target), "Color Adjust", shader, parameters, filter));
    }
}
```

The pass itself (`Assets/Scripts/FullscreenPass.cs`) reads the source, draws into a new transient and copies the result back:

```csharp
public static RenderTexture Add(RenderFeatureBuilder builder, RenderTexture source, string name, ulong shader, Vector4 params0, Vector4 params1)
{
    RenderTexture result = builder.CreateTexture(name);
    RenderPassBuilder pass = builder.AddPass(name);
    pass.Read(source);
    result = pass.WriteColor(result, RenderLoad.DontCare);
    pass.SetExecute(commands =>
    {
        commands.BindShader(shader);
        commands.PushConstants(new Constants(commands.TextureIndex(source), params0, params1));
        commands.DrawFullscreen();
    });
    return builder.Copy(name + " Copy", result, source);
}
```

- `[RenderFeature]` registers the type when the scripts load (`GameScriptHost` does it before `[GameInit]` and `[GameReload]`), so it appears in the Pipeline Editor's Add Feature picker. `RenderFeatures.Add(instance, options)` adds an instance from code, as SampleGame's `PostEffects.cs` does.
- Writing a texture returns a new **version** of it (`RenderTexture` is an index plus a version). Passes that read the old version run before the writer; `builder.Set(slot, version)` publishes the result for the features after this one.
- `Settings` inside `Setup` is the view's blended block (pipeline asset, then volumes), otherwise the instance's own. `RenderFeatures.SetSetting(handle, "Contrast", 0.2f)` changes one by name from any module.
- A throwing setup or execute disables the feature, logs once and rolls the graph back to what it was before that feature (`RenderFeatureState.Failed`). Setting `Enabled = true` retries it.
- Instances of a project's types go away with the scripts, so a hot reload adds them again (`[GameReload]`).

### Builder API

| `RenderFeatureBuilder` | What it gives |
|---|---|
| `Get(slot)` / `Set(slot, texture)` | Read a slot's current texture, publish a new version |
| `CreateTexture(name, scale)`, `CreateFloatTexture`, `CreateTexture(name, w, h)` | Transient textures, sized from the view unless given |
| `AddPass(name)`, `AddComputePass(name)` | Raster and compute passes (`RenderPassBuilder`) |
| `Copy`, `Downsample`, `Blur`, `Upsample` | Built-in filter passes (SampleGame's `Bloom.cs` builds its mip chain from them) |
| `DrawObjects(name, color, ref depth, tags, material, flags)` | Draw scene objects with given pass tags, optionally with an override material or only the editor selection |
| `History(name, out current, out previous)` | A texture kept across frames per view, for temporal effects |
| `View` | The view's kind, size, id, frame and view-projection matrix |

| `RenderPassBuilder` / `RenderPassCommands` | |
|---|---|
| `Read(texture)`, `WriteColor(texture, load, clear)`, `WriteStorage(texture, load)` | Declare accesses |
| `SetExecute(commands => ...)` | Encode the pass |
| `BindShader`, `PushConstants<T>`, `TextureIndex`, `StorageIndex` | Pass shaders read bindless textures by index |
| `Draw`, `DrawFullscreen`, `Dispatch`, `DispatchOverTarget` | Draws and dispatches |

### A feature in C++

Native modules use the same ABI (`xgBase/public/xgRenderPass.h`) through the header-only wrapper `xgRenderPass.hpp`: `xg::render::Feature<Settings>`, `Slot`, `RegisterFeatureType<T>`, `AddFeature`, and a `FeatureBuilder` with the same methods as the C# one. Every call into a feature's tables is validated, and the engine drops a module's features after its `Shutdown`. The engine's own test feature registers from `xgGameKernel` and from C# with the same result (`XG_RENDER_FEATURE_TEST`).

### Pass shaders

A pass shader is an HLSL asset with `//@pass fullscreen` that includes `pass.common.hlsli`. It reads inputs by index (`XGLoadInput`), takes four float4 parameters (`XGParams[0..3]`), and is compiled by DXC for both backends with an LDR and an HDR pipeline. Compute passes use `SurfaceShaderKind::Compute` (`engine/assets/shaders/pass.grayscale.compute.hlsl` is a sample).

```hlsl
//@pass fullscreen
#include "pass.common.hlsli"

float4 PSMain(XGFullscreenOutput input) : SV_Target
{
    float4 color = XGLoadInput(0, int2(input.pos.xy));
    return float4(color.rgb * exp2(XGParams[0].x), color.a);
}
```

### No-code features

Two built-in types need no code at all:

- **`xg.FullscreenPass`**: a Shader asset and `Param0..3` (mapped to `XGParams`), at `AfterPost`.
- **`xg.DrawObjects`**: draws scene objects that carry given pass tags, with an optional override material, at `AfterOpaque` or `BeforePost`.

The editor's selection outline is built from them: a mask through `DrawObjects` with the selected objects only, then `pass.outline.hlsl`, in Scene views at `AfterPost`.

---

## Pipeline assets

A pipeline asset (`.xrp`) stores only what a project changes on top of a base: which feature instances run, in which gap and order, in which view kinds, from which tier, with which slot bindings and settings. SampleGame's `Pipelines/Showcase.xrp`:

```json
{
  "version": 1,
  "base": "xg.Forward",
  "features": [
    {
      "id": "b5091fbc65f94111",
      "type": "sample.ColorAdjust",
      "name": "Game Grade",
      "gap": "afterPost",
      "views": [ "game" ],
      "settings": { "Exposure": [ -2.3 ], "Contrast": [ 0.15 ] },
      "tiers": { "low": { "enabled": false } }
    },
    {
      "id": "3332817e3c824f81",
      "type": "sample.Vignette",
      "name": "Soft Vignette",
      "gap": "afterPost",
      "minTier": "medium",
      "settings": { "Intensity": [ 0.3 ] },
      "tiers": { "high": { "settings": { "Intensity": [ 0.45 ] } } }
    }
  ]
}
```

- **Base** picks `xg.Forward` or `xg.Deferred`. Surface shaders compile a G-buffer stage, so the same materials work in both.
- **Tiers**: Low, Medium and High. A feature can start at a tier (`minTier`) and override its settings or turn off per tier.
- **Code instances**: features that code adds show as "Added by Code". The asset can store setting overrides for them and hold them on or off; right-clicking a setting goes back to the code's value.
- The engine applies the assigned pipeline every frame (`xgCore/RenderPipelines.*`), so Play Standalone and the player run it too. Project Settings > Rendering assigns a default, a Scene and a Game pipeline and the tier (`ProjectSettings/Rendering.json`). Without one, `gameroot/engine/assets/pipelines/forward.xrp` is used; previews and thumbnails use `preview.xrp`.
- A feature whose type isn't loaded (its module is gone, or its C# didn't compile) stays in the asset, shows greyed and is skipped.
- At run time, `RenderPipeline.Active.Get<T>(name)` returns a live instance, and Stop restores the pipelines as they were before Play.

### Pipeline Editor

![Pipeline Editor](images/pipeline-editor.png)

Double-click an `.xrp` in the Navigator (or Scene > Assets > Edit Pipeline). The left column has the tools (Auto Apply, Preview, Save, Revert, Save As, Add Feature, Remove, Move Up/Down, Frame Graph) and the feature tree: the base's locked rows, each gap with its instances, and an eye per row that says whether it runs for the preview's view kind and tier (Runs, Skipped or Failed; skipped rows are greyed). The preview renders the draft with its own camera, following the Scene camera until it's dragged, with tier buttons and Scene/Game kind. **Stage Preview** cuts the frame before or after the selected feature, to see exactly what it changes. The right side shows the selected feature: where it came from, its gap and views, its slot bindings and its settings, drawn with the usual property fields.

---

## Profiles and volumes

A setting profile (`.xpp`) overrides render feature settings by feature type and setting name. A `Volume` component on an actor applies a profile globally or inside a box or sphere, fading in over its blend distance, in priority order and scaled by its weight. Every frame, each world view blends the volumes at its camera's position into the feature settings of that view. SampleGame's "Global Look" applies `Warm.xpp` everywhere, and "Noir Zone" turns the room black and white around the mirror camera. Volumes draw their shape in the Scene view through `IDrawGizmos` (see [Actors and components](xge-components.md#gizmos)).

## Render textures

A render texture asset (`.xrt`) is a camera target: set a `Camera`'s Target to it and sample it from a material. The renderer plans render textures before setup and only renders those that something on screen reads (shown in UI, sampled by a drawn material, or fixed to update always). A material that samples the texture its own camera draws gets white instead of a feedback loop. SampleGame's Mirror uses one.

---

## Frame panel and debug views

![Frame panel, graph view](images/frame-panel-graph.png)

View > Tool Windows > Frame (or the Pipeline Editor's Frame Graph button) opens a read-only view of the last compiled frame:

- **Tiles**: frame rate, GPU and CPU frame time, passes (culled, recording chunks), pipeline variants against the budget, transient VRAM (aliased against unaliased), graph cache hits and render textures.
- **List**: every pass grouped by view, with its owning feature and its GPU time. Select a pass for its accesses and barriers.
- **Graph**: the same frame as a graph of passes or of features, with chains laid out in rows and merges drawn as dashed edges. Selecting a node lights its upstream path; hovering an edge names both ends and the resources between them. **Export** writes a Graphviz `.dot` file to `Library/Debug/`.
- **Resources**: transient textures with their size and lifetime bars, and a viewer for any resource (channels, auto range).

![Frame panel, list view](images/frame-panel-list.png)

The Scene and Game panels have a view-debug popup: Lighting, Albedo, Normals, Roughness, Overdraw and False Color modes, a luminance histogram, solo/without/before/after a feature, and an A/B split that compares two modes side by side.

---

## Diagnostics

| Variable | Effect |
|---|---|
| `XG_RENDER_STATS=1` | Logs CPU and GPU frame times, per-view draws and culls, and compile cache counts |
| `XG_RENDER_GRAPH_DUMP=1` | Logs graph recompiles with the reason and the pass list |
| `XG_RENDER_NO_ALIAS=1` | Turns transient aliasing off |
| `XG_RENDER_PARALLEL=0`, `XG_RENDER_PARALLEL_CHUNKS=<n>` | Single-threaded recording, or a fixed chunk count |
| `XG_RENDER_PIPELINE_CACHE=0`, `XG_RENDER_SYNC_PIPELINES=1` | No pipeline cache file, or compile material pipelines on the render thread |
| `XG_RENDER_FEATURES=0` | Skips every module feature |

GPU captures (PIX, RenderDoc) show named passes and named resources. The headless suite `tools/verify/xgRenderGraphVerify` checks the compiler, aliasing, the compile cache, command streams, history, readbacks, setting volumes and the asset formats without a GPU. `tools/verify/RenderParity.ps1` checks that the native exports, the C# `LibraryImport`s and the ABI struct sizes agree.

---

## Code map

| Piece | Where |
|---|---|
| RHI and backends | `xgRenderGraph/rhi/`, `xgRendererDX12/DX12Device.*`, `xgRendererVulkan/VulkanDevice.*` |
| Graph, executor, aliasing, cache, history, readback | `xgRenderGraph/graph/` |
| Base features and gaps | `xgRenderGraph/features/ForwardFeatures.cpp`, `ExternalFeatures.*`, `SettingVolumes.*` |
| Renderer ABI | `xgCore/public/xgRenderer.h`, `xgBase/public/xgRenderPass.h`, `xgRenderPass.hpp` |
| Engine side (pipelines, no-code features, volumes, cameras) | `xgCore/RenderSceneSystemImpl.*`, `RenderPipelines.*`, `NoCodeFeatures.*` |
| C# API | `xgSharedKit.Managed/RenderFeatures.cs`, `RenderFeatureSettings.cs`, `RenderPipelineInfo.cs`, `Rendering.cs`, `RuntimeGeometry.cs` |
| Built-in shaders | `xgShaders/src/` (`pass.*.hlsl`, `scene.*.hlsl`), engine pass shader assets in `gameroot/engine/assets/shaders/` |
| Editor | `xgEditor.CoreCLR/editor/pipeline/`, `editor/frame/`, `editor/scene/ViewDebug.cs`, `SelectionOutline.cs` |
| Assets | `xgEditorKit.Managed/assets/PipelineAssets.cs`, `ProfileAssets.cs`, `RenderTextureAssets.cs` |

---

## Future design

Not implemented yet:

- **Async compute and finer synchronisation:** a compute queue with overlap, DX12 Enhanced Barriers, instancing.
- **GPU-driven geometry:** GPU culling and indirect draws from the GPU scene (the instance buffer already exists), meshlets (built at import already), optional mesh shaders, a visibility buffer and picking from ids.
- **Ray tracing:** acceleration structures, ray-query shadows, AO and reflections with denoisers, a temporal upscaler, and later a reference path tracer as a base pipeline.
- **Render textures:** 3D textures (a grading LUT), formats other than RGBA8 sRGB.
- **Editable graphs:** editing pipelines as node graphs, only if projects need more than gaps and slots.
