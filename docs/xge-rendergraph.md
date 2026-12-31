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
| Pipeline assets (`.xgp`), quality tiers, Pipeline Editor | Working |
| Moods (`.xcl`) and Mood Zones | Working |
| Render textures (`.xcr`), drawn only when read | Working, 2D RGBA8 sRGB |
| Frame panel (passes, GPU timings, resources, frame graph), view debug modes | Working |
| Instancing (draws sharing pipeline, material and mesh become one draw over the GPU scene) | Working |
| GPU frustum culling with indirect draws (long draw lists) | Working |
| GPU occlusion culling (objects hidden behind others) | Working |
| Meshlet culling (parts of detailed meshes that are out of view or hidden) | Working |
| Async compute, mesh shaders, ray tracing | Planned |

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
  mood zones, pipelines)                          │ graph/         RenderGraph → compile → GraphExecutor │
        │  draws, lights, cameras, views          │ scene/         GpuScene (instances), GPU culling     │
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
  View.Cull         GPU culling (compute)   View.Cull
  View.Shadow       sun shadow cascades     View.Shadow
  View.Clear                                View.Clear
  View.Depth        only for that gap       View.Lit
  ── gap BeforeLighting ──                  View.GBuffer          up to 4 targets
  View.Lit                                  View.Occlusion        what the first draws hide
  View.Materials                            View.GBuffer.Late     what came into sight
  View.Scene        lit surface draws       ── gap BeforeLighting ──
  View.Occlusion    what those draws hide   View.DeferredLighting
  View.Scene.Late   what came into sight    View.BounceLight      only with bounce light
  View.Surfaces     only with bounce light  View.Materials        forward-only shaders
  View.BounceLight  only with bounce light  View.Scene            forward-only shaders
  View.Velocity     only when something reads it   (same gaps and tail)
  ── gap AfterOpaque ──
  View.TemporalAA   only with TAA
  ── gap BeforePost ──
  View.OutputTransform  HDR → sRGB (exposure, tonemap)
  View.AntiAliasing     smooths the edges (FXAA or SMAA), not after TAA
  ── gap AfterPost ──
  View.Grid
  View.DebugLines   DebugDraw and Gizmos lines
  ── gap Overlay ──
  UI                after all views, per window surface
```

- Before the views, `LightShadows.Atlas` draws the shadow maps of point and spot lights (see [Light shadows](#light-shadows)).
- The view colour is a transient `RGBA16F` (HDR) until `View.OutputTransform`, which applies the exposure of the [moods](#moods-and-mood-zones) at the camera and the tonemap curve of the mood or pipeline (Neutral, ACES, Reinhard or None) and encodes into the view's persistent sRGB output.
- `View.AntiAliasing` smooths the edges in the finished picture (see [Anti-aliasing](#anti-aliasing)). Everything drawn after it stays as it is.
- A **gap** is a named place where module features run. Each gap has a format class: `AfterOpaque` and `BeforePost` see the HDR colour, `AfterPost` and `Overlay` see the sRGB colour. `BeforeLighting` has no finished colour yet: only feature types that name it can go there.
- The built-in **Ambient Occlusion** (`xg.AmbientOcclusion`, gap `BeforeLighting`) darkens the ambient light where surfaces are close together. It works in both pipelines. In `xg.Forward` the depth is drawn first (`View.Depth`), only while something runs in this gap; surfaces whose shader has its own vertex stage, cuts pixels out (`discard`, `clip`) or leaves `DepthOnly` out of its `//@tags` get no ambient occlusion there and cause none. It publishes `xg.View.AmbientOcclusion`, which the lighting reads.
- **Bounce Light** (a setting of Ambient Occlusion, 0 by default) lets lit surfaces send their color on to the ones around them, up to **Bounce Radius** metres away: a red wall tints the floor in front of it. 1 is as much as they really send; only surfaces in the picture send any. Moods can change both settings. The view adds it right after its lighting (`View.BounceLight`). `xg.Forward` draws its surfaces once more for it (`View.Surfaces`), so it costs more there.
- Base features are locked: a pipeline asset can't move, remove or turn them off, because later passes read what they write.
- The engine puts no look effects in a base. [Color Grading](#color-grading) and [Eye Adaptation](#eye-adaptation) are built-in features a pipeline adds. Bloom and vignettes are user content (SampleGame has its own), added in gaps.

### Light shadows

A point or spot light with **Cast Shadows** in its Flags throws shadows, in forward and deferred views. Surfaces need nothing for it: every shader that uses `XGLighting` or `XGLightingAt` gets them.

- All shadow maps are tiles of one texture. Project Settings > Rendering > **Light Shadow Atlas** sets its size: 4096 (64 MB, the default), 2048 (16 MB, softer shadows when many lights cast) or Off. It applies at once and to built games. The texture is made when the first light casts and freed when none has for a while. The Scene, Game and mirror views share the tiles.
- A light's tile has 1024, 512, 256 or 128 pixels a side, by how large the light's range is on screen in the view that shows it largest. A light whose range no view can see gets none.
- A spot light takes one tile. A point light takes six, one per direction, and so does a spot wider than 120 degrees, minus the ones its cone doesn't touch. That makes a point light the most expensive one: use a spot where it does the job.
- **Shadow Projection** (shown for point lights only) chooses how its shadow maps look around: **Cube Map** (default) with six flat ones, or **Dual Paraboloid** with two curved ones, up and down. Dual Paraboloid has about 25% less to draw when its tiles are redrawn (a moving light or moving objects), and less gain when most objects are in range. Reading them costs the same, and a still scene draws neither. It bends only the corners of triangles, so it needs finely split meshes around the light. Large faces with few triangles, such as a floor or wall made of two, get shifted shadow edges, and near the light they can let light through. Keep Cube Map there.
- When the tiles don't fit, the largest get smaller: eight point lights have 512 each with the 4096 atlas and 256 with 2048. While something is hidden in the editor, the Scene view needs tiles of its own, so shadows can look softer there than in the game.
- The sun's Shadow Strength and its two bias values apply to these shadows too; without a sun they use the defaults. Shadow Distance and Shadow Resolution are for the sun only.
- Objects with a shader that has no `ShadowCaster` tag don't cast. A lamp whose light sits inside its own mesh is dark outside of it.
- A tile is kept until something it shows changes: its light moves or changes range or angle, a mesh in its view moves, appears, disappears or gets another shader, or the light needs another size. A still scene draws no shadow maps, and an actor that moves near one light costs only the tiles it touches. The Frame panel lists `LightShadows.Atlas` in frames that draw some, and its **Light shadows** tile shows how many tiles are in use. The tooltip adds how many lights cast, how many tiles this frame drew, how full the atlas is and its memory.
- Changing a material's colours, selecting an actor or moving something out of reach of every light redraws nothing.
- Only the first 8 lights of a scene light it, so at most 8 cast.

### Anti-aliasing

Project Settings > Rendering > **Anti-Aliasing** smooths the edges of objects in the Scene and Game views, previews, render textures and built games, in both pipelines. It applies at once. Pointing at an option in the open list shows a card with a picture.

| Option | What it does |
|---|---|
| By Quality Tier | FXAA in the Low tier, SMAA in Medium, TAA in High. Off without a graphics card |
| Off | Every pixel shows what lies at its middle |
| Low (FXAA) | Fast Approximate Anti-Aliasing: one pass that finds edges and blends along them. 0.08 ms, softens fine textures a little |
| Medium (SMAA) | Subpixel Morphological Anti-Aliasing: three passes that work out the shape of every edge. 0.2 ms, cleaner edges |
| High (TAA) | Temporal Anti-Aliasing: the scene is drawn shifted by another part of a pixel every frame and mixed into the frames before. 0.2 ms, also gets wires, fences and fine patterns right; a little softer in motion |

The times are for 1920 x 1080 on an RTX 3070 Ti. A game's own graphics menu can call `RenderFeatures.SetAntiAliasing(AntiAliasing.FXAA)`.

About TAA:

- Only the game's own view uses it: the Game view and built games. The Scene view, previews, thumbnails, render textures and views that keep their contents get SMAA.
- While nothing changes, the picture settles within 16 frames and then stays exactly the same.
- It follows objects by their transforms. What moves without one (a shader that moves vertices, an animated texture, a mesh changed by a script) and see-through surfaces have no motion of their own and look softer while they move.
- When the camera turns or moves quickly, thin things can flicker more than with SMAA.
- After a camera cut it starts over with the new picture.
- World UI, debug lines and the grid are drawn after it and don't tremble.

- Features in the gap `AfterPost`, world UI drawn after post effects, the game's UI, the grid and gizmos come later and stay sharp.
- Both work on one picture at a time, so things thinner than a pixel still flicker when the camera moves.
- Views that keep their picture (No Clear) and debug views that show surface data aren't smoothed.
- The grid, gizmos and debug lines are always drawn with soft edges, one pixel wide at every angle. This is not part of the setting.

### Color grading

Add **Color Grading** (`xg.ColorGrading`) in the Pipeline Editor to change the look of the picture. A pipeline holds the values, a mood can override each of them, and moods fade between them. Without the feature, or with every value at its default, the picture is the same to the bit. It costs about 0.013 ms at 1920 x 1080 (RTX 3070 Ti).

| Setting | Range | Default | What it does |
|---|---|---|---|
| Temperature | 2,000 to 15,000 K | 6,500 | Higher is warmer, lower is cooler |
| Tint | -1 to 1 | 0 | From green to magenta |
| Slope (r, g, b, all) | 0 to 4 | 1 | Multiplies |
| Offset (r, g, b, all) | -1 to 1 | 0 | Adds. 0.057 is one stop |
| Power (r, g, b, all) | 0.1 to 4 | 1 | Bends the middle: above 1 is darker |
| Saturation | 0 to 4 | 1 | 0 is grey |

- Slope, Offset, Power and Saturation are the ASC CDL, the standard other color tools use. **Import CDL** and **Export CDL** read and write `.cdl`, `.cc` and `.ccc`. The file holds the combined numbers: "all" is multiplied or added in.
- The CDL always works in **ACEScct**. CDL files don't say their color space, so one made in another space imports with the right numbers but looks different.
- The grade runs in the output transform, after the exposure and before the tonemap. Pick the **Tonemap** first: it changes how a grade looks. The UI isn't graded.
- Pointing at a setting, or at an option in the Tonemap list, shows a card with a picture.
- SampleGame's `KatamariDemoSee` mood has a grade.

### Eye adaptation

Add **Eye Adaptation** (`xg.EyeAdaptation`) and the picture adjusts to the light like an eye: a cave is dark at first, then details appear. It multiplies the mood's Exposure. It costs about 0.03 ms at 1920 x 1080 (RTX 3070 Ti).

| Setting | Default | In moods | What it does |
|---|---|---|---|
| Strength | 0.6 | yes | How much of the difference is evened out. 0 is off |
| Neutral Brightness | 0 | yes | A scene this many stops from middle grey stays as it is |
| Max Brighten, Max Darken | 3 stops | yes | The most it changes |
| Time to Dark | 2 s | yes | 90% of the way when it gets darker |
| Time to Bright | 0.5 s | yes | 90% of the way when it gets brighter |
| Ignore Darkest, Ignore Brightest | 10% | no | Shares of the picture that don't count, such as lamps |

- A new one runs in Game views and built games only. Tick Scene Views to have it there too. Render textures never adapt; the view that shows them does.
- It runs first in its gap, whatever its place in the list, so the features after it can read `xg.View.Exposure` (red: the factor, green: in stops). SampleGame's Bloom does, so what glows is what looks bright.
- The first frame and a camera cut take the new value at once. A new view size goes on.
- The Histogram of the view options shows how far the view has adapted.
- Bright scenes get darker with it. To keep a scene's look, set its mood's Neutral Brightness to the scene's own brightness: with adaptation off, read the average off the Histogram.
- To use it in some scenes only, set Strength to 0 in the pipeline and raise it in their moods. At 0 it costs nothing.
- SampleGame does that: only the `KatamariDemoSee` mood turns it on, for the way in and out of the Dark Hall.

### Soft shadows

A real shadow is sharp where an object touches the ground and wider the farther the object is from it, because a lamp or the sun has a size. Give a light one in the Inspector:

- **Source Angle** (directional lights, in degrees): how large the sun looks. The real sun is 0.53. New lights have 0.5.
- **Source Radius** (point and spot lights, in meters): the size of the lamp. New lights have 0.05. The Scene view draws it as a small sphere while the light is selected.
- 0 gives every edge the same narrow width. Lights saved before these fields existed have 0, so old scenes keep their look.

In code: `Light.SourceAngle` and `Light.SourceRadius`.

How well soft shadows are drawn is up to the project: Project Settings > Rendering > **Soft Shadows**. It applies at once and to built games. Pointing at an option in the open list shows a card with a picture.

| Option | What it does |
|---|---|
| By Quality Tier | Off in the Low tier, Medium (O-PCF 8+8) in Medium, High (O-PCF 16+16) in High. Off without a graphics card |
| Off (Weighted 3x3) | Every shadow edge is equally narrow |
| Low (PCSS 8+8), Medium (PCSS 16+16) | Percentage-Closer Soft Shadows: looks for what casts the shadow, then filters as wide as its height calls for, with 8 or 16 taps each. Shadows of thin objects can get holes |
| Medium (O-PCF 8+8), High (O-PCF 16+16) | Occasional Percentage-Closer Filtering: first asks a small map of nearest and farthest depths whether a shadow edge can be near, and only then does the same. Thin shadows stay whole |

A game's own graphics menu can call `RenderFeatures.SetSoftShadows(SoftShadows.OPCF16)`.

- Shadows are blurred up to a limit, so far below a tall object, or with a very large light, they are narrower than real ones.
- Dual Paraboloid lights use PCSS also with the O-PCF options.
- Kept shadow maps stay kept: a still scene draws none, soft or not.

### Sun shadows

The scene's directional light casts through up to four shadow maps around the camera, called cascades: small and sharp up close, wide and coarser far away. The first directional light with **Cast Shadows** is the sun, and its Inspector has the settings:

- **Shadow Cascades**, 1 to 4 (4 is the default). One map covers everything evenly, which suits a small scene or a camera from above. More are sharper near the camera.
- The coloured bar shows how the cascades share the Shadow Distance. Drag a white divider, or edit a **Cascade End** in the rows below it, in meters or percent. The last cascade always ends at the Shadow Distance. Each row also shows how large one shadow texel is on the ground there: a smaller number means a sharper shadow.
- **Presets** set all ends at once: Even, Balanced (the default) or Near, which keeps the first cascades close to the camera. Changing the number of cascades goes back to Balanced. In code, set `Light.ShadowCascades` and then `ShadowCascadeSplits`; `SunShadows.Splits(count, spread)` makes the presets.
- **Shadow Resolution** (Project Settings > Rendering) is the width of the texture they share. With 2048, one cascade has 2048 pixels a side and takes 16 MB, two have 1024 each and take 8 MB, three or four have 1024 each and take 16 MB. Every view with a sun shadow has a texture of its own.
- To see which cascade covers what, pick **Shadow Cascades** in the Scene view's view-debug popup. The scene turns grey, tinted in the bar's colours: 1 green, 2 blue, 3 yellow, 4 red. Colours blend where the shadows do, and what lies past the Shadow Distance stays grey.

The maps are kept between frames. Turning the camera or standing still draws nothing, walking draws only the strips that come into range, and a moving actor only the part it touches. A sun that turns is drawn again whole each frame, so for a time of day turn it in steps where you can. A Scene view set to orthographic uses one cascade. The Frame panel's **Light shadows** tooltip shows how many cascades there are and how many were drawn.

---

## Render features

A render feature **type** declares slots, settings and a setup function. Instances of a type are placed in a gap, either by code or by a pipeline asset. Setup runs when the view's graph is rebuilt, and adds passes through a builder; execute callbacks only encode commands.

### Slots

A slot is a texture the feature reads or writes, bound by name to an entry of the view:

| Binding | Meaning |
|---|---|
| `xg.View.Color` | The view's colour at that point (the default) |
| `xg.View.Depth` | The view's depth |
| `xg.View.AmbientOcclusion` | How much ambient light reaches each pixel (red, 1 = all). A feature publishes it as `new:xg.View.AmbientOcclusion`, as large as the view |
| `xg.View.Velocity` | How far each pixel moved in the view since the last frame, in UV (now minus then; red across, green down). Read only, from After Opaque on. It is drawn only while a feature reads it or TAA is on |
| `<entry>` | An entry a feature earlier in the frame published |
| `new:<entry>` | Publish a new entry that later features can bind |

Each slot has an access (`Read`, `Write`, `ReadWrite`), a format class (`Any`, `Color`, `Depth`, `HDR`, `LDR`) and can be optional. A slot whose class doesn't fit the gap is refused, and the Pipeline Editor shows the problem on the slot row.

### A feature in C#

From SampleGame (`Assets/Scripts/Rendering/ColorAdjust.cs`). The public fields of the settings struct are the feature's settings; `[Setting]` gives a range and a display name, and the struct's constructor gives the defaults:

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

The pass itself (`Assets/Scripts/Rendering/FullscreenPass.cs`) reads the source, draws into a new transient and copies the result back:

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
- `Settings` inside `Setup` is the view's blended block (pipeline asset, then the moods), otherwise the instance's own. `RenderFeatures.SetSetting(handle, "Contrast", 0.2f)` changes one by name from any module.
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

A pipeline asset (`.xgp`) stores only what a project changes on top of a base: which feature instances run, in which gap and order, in which view kinds, from which tier, with which slot bindings and settings. SampleGame's `Pipelines/Showcase.xgp`:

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
- The engine applies the assigned pipeline every frame (`xgCore/RenderPipelines.*`), so Play Standalone and the player run it too. Project Settings > Rendering assigns a default, a Scene and a Game pipeline and the tier (`ProjectSettings/Rendering.json`). Without one, `gameroot/engine/assets/pipelines/forward.xgp` is used; previews and thumbnails use `preview.xgp`.
- A feature whose type isn't loaded (its module is gone, or its C# didn't compile) stays in the asset, shows greyed and is skipped.
- At run time, `RenderPipeline.Active.Get<T>(name)` returns a live instance, and Stop restores the pipelines as they were before Play.

### Without a GPU

With a CPU driver the renderer saves work by itself:

- **Half resolution:** Scene views, Game views and render textures draw at half their size and are shown stretched. The UI stays sharp, and previews and thumbnails stay at full size. Project Settings > Rendering > 3D Resolution sets it to Automatic, Full or Half (`"resolution"` in `Rendering.json`); it goes along with Play Standalone and a built game, as `RenderScale` in their config. From code: `RenderFeatures.RenderScale`.
- **Unchanged views keep their picture:** outside Play mode, the Scene and Game views draw again only when something they show changed: the camera, objects, lights, materials, settings or debug lines. A render feature that moves by itself, from a clock for example, stands still meanwhile. Views with features that use history textures always draw. Games always draw.
- **Fewer driver threads** where waking threads is slow, as in many virtual machines. The log says so. Set `LP_NUM_THREADS` to choose the number yourself.

A pass then has a fixed price of its own, about 0.5 to 2 ms, however little it draws. Effects made of many small passes, such as a bloom, cost the most.

### Pipeline Editor

![Pipeline Editor](images/pipeline-editor.png)

Double-click an `.xgp` in the Navigator (or Scene > Assets > Edit Pipeline). The left column has the tools (Auto Apply, Preview, Save, Revert, Save As, Add Feature, Remove, Move Up/Down, Frame Graph) and the feature tree: the base's locked rows, each gap with its instances, and an eye per row that says whether it runs for the preview's view kind and tier (Runs, Skipped or Failed; skipped rows are greyed). The preview renders the draft with its own camera, following the Scene camera until it's dragged, with tier buttons and Scene/Game kind. **Stage Preview** cuts the frame before or after the selected feature, to see exactly what it changes. The right side shows the selected feature: where it came from, its gap and views, its slot bindings and its settings, drawn with the usual property fields.

---

## Moods and Mood Zones

A mood (`.xcl`) is a look you can switch: it overrides values that a pipeline or the engine would otherwise supply. It can hold:

- **Environment** (Mood Only): ambient, sky colour, fog and exposure. No pipeline step has these.
- **Output Transform**: the tonemap curve. The pipeline has the default, also per quality tier (select `View.OutputTransform` in the Pipeline Editor).
- **Reverb**: the echo at the audio listener (see [Audio](xge-audio.md#reverb)).
- **Feature settings** marked for moods, `[Setting(InMood = true)]` in C# or `RenderSettingFlags::InMood` in C++. Overrides of settings without the mark are ignored, with one warning. A mood can't add or remove features.

Every view resolves the moods at its own camera, lowest to highest:

1. The project's **Default Mood** (Project Settings > Rendering).
2. The **scene's** mood ([Scene Settings](xge-scenes.md#scene-settings)). With several scenes loaded one is in use; when that changes, the whole look fades, also the values only one of the two sets.
3. **Mood Zones** the camera is in. A `MoodZone` component applies a mood everywhere or inside a box or sphere, fading in over its blend distance and scaled by its weight. A higher Priority covers a lower one; zones of the same Priority mix by their weights, so the order they load in doesn't matter. The Inspector names the zones a zone mixes with.
4. Moods pushed by **scripts** (below); a later one covers an earlier one.

On/off values and the tonemap can't fade, so they switch at half weight. A mood whose Visuals are set to None changes nothing but keeps its values in the file.

**Editing.** Select a mood, a Mood Zone or a scene in the Hierarchy: all three show the same cards, so you can edit the assigned mood where it is used. Tabs: All, Visuals and Audio. Change a value to override it (marked `*`); right-click a row for Drop Override, or a card's title for Drop All Overrides. New... and Duplicate... make a mood and assign it. Unapplied changes are shared by every Inspector that shows the mood, and take effect with Apply. The Not Marked for Moods card lists overrides that are ignored.

In the Pipeline Editor a setting that moods may change is marked In Mood. When a mood overrides it at the Scene view's camera, the mark shows that mood's name; click it to select the mood.

### Mood Map

Window > General > Mood Map shows the whole stack as a graph: the project, the scene in use, the zones and pushed moods, each with its weight at the camera right now (in play mode, zones that only change the reverb go by the listener). Select a node to edit it in the Inspector; double-click it to preview its transition. The **Values** tab lists every value with the layer it comes from.

**Live Preview** lets the Scene view's camera trigger Mood Zones, so you can fly through a level and see and hear them change. Edits show at once in the views; the game gets them with Apply. While the map is open, the Scene view draws each zone's box and its blend distance.

### Projects from before moods

Older projects have a Scene Environment and Reverb Zones, which no longer exist. The editor asks to convert them when it opens such a project:

- Each scene gets a mood named after it, in `Assets/Moods`, with the old environment's values. A scene that had a mood gets a copy with the missing values added.
- Shadow Distance, cascades, strength and biases move to the scene's directional lights that cast shadows. Shadow Resolution becomes one setting for the project, the largest a scene had.
- A Reverb Zone becomes a Mood Zone of the same shape. Zones that sound the same share a mood.

Until then those scenes show the default look, and saving one drops its old values. A directional light with Cast Shadows now casts without needing anything else in the scene.

**From scripts.** Push a mood over everything else and pop it again, with fades in seconds. A mood can also be made in memory:

```csharp
MoodHandle storm = Moods.Push(stormMood, fadeSeconds: 5.0f);   // an AssetReference to a .xcl
storm.Pop(fadeSeconds: 3.0f);

using Mood flash = Mood.Create().Set(Moods.EnvironmentSection, "Exposure", 4.0f);
MoodHandle hit = Moods.Push(flash);
hit.Pop(0.3f);                                                 // still fades out after flash is disposed
```

`MoodHandle.Weight` is how far it has faded in and `IsActive` whether it is still applied. `Set` on a pushed mood shows at once. Fades use real time, so they go on while the game is paused. Whatever is still pushed goes away with the module and when play mode stops.

`Moods.At(type, setting, position)` gives the mood on top of a setting (all zeros for one made by a script) and `Moods.ValueAt(section, setting, position)` an environment value.

SampleGame's "Global Look" applies `Warm.xcl` everywhere, and "Noir Zone" turns the room black and white around the mirror camera. Zones draw their shape in the Scene view through `IDrawGizmos` (see [Actors and components](xge-components.md#gizmos)). Projects saved when these were called setting profiles and the `Volume` component still load; scripts that use `Volume` need the new name.

## Render textures

A render texture asset (`.xcr`) is a camera target: set a `Camera`'s Target to it and sample it from a material. The renderer plans render textures before setup and only renders those that something on screen reads (shown in UI, sampled by a drawn material, or fixed to update always). A material that samples the texture its own camera draws gets white instead of a feedback loop. SampleGame's Mirror uses one.

---

## Instancing

Draws that share a pipeline, a material and a mesh are drawn as one instanced draw call. Nothing has to opt in. Mesh Renderers, Archetype Drivers, `Graphics.DrawMesh` and material previews all go through it, in every pass that draws scene meshes: forward, G-buffer, shadow casters, the overdraw view and `xg.DrawObjects`. This section shows how to get the most out of it, what happens in a frame, and what a shader needs.

### Getting draws batched

A batch is a run of draws with **the same mesh and the same material** (the pipeline follows from the material's shader). So:

- **Share materials.** A hundred props that each have their own `.xcm`, even with identical settings, are a hundred batches. Point them at one material and they become one draw call.
- **Share meshes.** Each model part is its own mesh. A model with 5 parts placed 200 times makes 5 batches of 200, not 1,000 draws.
- **Vary per object through the transform only.** Position, rotation and scale come from the instance, so they cost nothing. Anything that lives in the material (colour, textures, parameters) splits the batch.
- **Shadows batch on their own terms.** The shadow pass only needs the shadow pipeline and the mesh, so draws with different materials on the same shader still share a shadow batch.

From a C# script, drawing many copies of one mesh with one material is enough. Here `_trunk` and `_bark` were made once in a `[GameInit]` method with `Mesh.Create` and `RuntimeMaterial.Create` (see `RuntimeGeometry.cs`):

```csharp
using xg;
using xg.math;

public static class Forest
{
    static Mesh _trunk;
    static RuntimeMaterial? _bark;

    [GameUpdate]
    public static void Update(float deltaTime)
    {
        if (!_trunk.IsValid)
            return;
        Matrix4x4 world = default;
        world.m00 = world.m11 = world.m22 = world.m33 = 1.0f;
        for (int i = 0; i < 1000; ++i)
        {
            world.m30 = (i % 32) * 2.0f;
            world.m32 = (i / 32) * 2.0f;
            Graphics.DrawMesh(_trunk, world, _bark);
        }
    }
}
```

While the game plays, that's 1,000 meshes in one draw call per view, plus one in the shadow map when the view has a sun shadow. The same holds for 1,000 actors with a `MeshRenderer` on the same model and material.

### What happens in a frame

1. **The GPU scene.** Before anything records, the renderer turns each render world's draw list (and each view's material draws) into one 144-byte instance per draw: the world matrix, last frame's matrix, the world-space bounds, mesh, material and flags (`scene/GpuScene.*`). It looks only at the draws the engine reports as changed and uploads those that really differ, so a static scene costs nothing, whatever its size. The buffer lives on the GPU and stays readable by shaders.
2. **Collect and sort.** Each pass culls its draws against the view and sorts them by a 64-bit key: layer, pipeline, material, mesh, then depth (`graph/DrawSource.*`). Draws that can share a draw call end up next to each other, front to back inside the run.
3. **Batch.** `BuildBatches` cuts the sorted list into runs that really share the mesh and material. It compares the draws themselves, because two different materials can share a key.
4. **Record.** For each batch the pass binds the pipeline and material once, writes the batch's draw indices (one `uint` each) into the frame's upload memory, and records one `DrawIndexed(indexCount, ..., instanceCount)`. The 128 bytes of push constants (`DrawConstants`, `xgShaders/xgShaderTypes.h`) carry the view-projection and where to find things: the GPU scene buffer, and the index list's buffer and offset.
5. **Shade.** The vertex shader takes `SV_InstanceID`, reads the draw index from the list, then that instance's world matrix from the GPU scene, both through the bindless buffer array `XGBuffers[]`.

```
DrawConstants ──▶ ListBuffer @ ListOffset:  [ 7, 12, 13, 40, ... ]   one uint per SV_InstanceID
                                              │
                  InstanceBuffer (GPU scene): ▼  instance 12 = { world rows, prev world, bounds, mesh, material, flags }
```

Per-view draws set with `SetRenderViewDraws` (`View.Lit`) aren't in any GPU scene. They are drawn one at a time with the world matrix in the push constants ("direct" draws). The same shaders handle both: `InstanceBuffer = 0xFFFFFFFF` means direct.

### GPU culling

Lists with at least 256 draws are culled on the GPU instead of in steps 2 to 4. The renderer keeps their instances grouped into **bins**, one per mesh and material, and the CPU only goes through the bins:

1. **Cull.** Three compute passes per view (`View.Cull.Test`, `.Count`, `.Compact`) test every instance's world bounds against the camera, and against the parts of the sun's shadow that are drawn. They write the visible instances of each bin next to each other and one set of draw arguments per bin.
2. **Draw.** Every pass that draws the list (scene, material, G-buffer, shadow, overdraw, `xg.DrawObjects`) binds each bin's pipeline and material and records one `DrawIndexedIndirect`. The vertex shader is the same: its index list now comes from the GPU.

Instances keep their list order inside a bin, so a still camera gives a still picture. The test may keep an object just outside the view that the CPU would skip, but never the other way round. Short lists (previews, thumbnails), the selection outline and devices without indirect draws use the CPU path.

A bin holds one material, so shadow passes, which used to merge materials, take more draw calls than on the CPU path.

### Occlusion culling

Scene draws that the GPU culls are also tested against what stands in front of them. A view draws them in two steps:

1. **Early.** Draw the instances that are in view and were visible last frame.
2. **Pyramid.** Reduce the depth buffer to a pyramid (`View.Occlusion.Depth`). Each texel holds the farthest depth of the pixels it covers, and each level is half the size of the one before.
3. **Test.** Compare the box of every instance in view with the pyramid (`View.Occlusion.Test`). It is hidden when its nearest point is behind the farthest depth stored where it would appear. The result is remembered for the next frame.
4. **Late.** Draw the visible instances that step 1 left out (`View.Scene.Late`, or `View.GBuffer.Late` in deferred views). With a still camera there are none.

What is remembered only decides which step draws an object, so the picture is the same after a camera cut or a fast turn. A wrong guess costs time, not pixels.

Boxes that touch the camera's near plane and meshes without bounds are never hidden. Shadows, material previews and the Overdraw and Wireframe views don't use occlusion culling. A Draw Objects feature that clears the depth or brings its own is culled on the CPU instead, since objects hidden in the view may show there.

### Meshlets

Import splits every model into meshlets: clusters of at most 64 vertices and 124 triangles. Where many triangles of detailed meshes are in view, the GPU culls those clusters one by one instead of whole meshes, so a large mesh only costs the parts that may show. It works in the same two steps as occlusion culling, for each cluster:

1. **Test.** For every instance, the clusters in view that were visible last frame (`View.Meshlets.Test`), then after the pyramid those that came into sight (`View.Meshlets.Late.Test`).
2. **List.** Write the triangles of those clusters into one index list per view (`View.Meshlets.Indices`), each mesh and material together and always in the same order.
3. **Draw.** One indirect draw per mesh and material, as before, with that list as its index buffer. The vertex shader reads the vertices from the mesh's buffer.

You don't have to turn it on. It is used when it is faster:

- the mesh has at least 96 meshlets (roughly 10,000 triangles), and
- at least 3 million triangles of such meshes are in view.

Below that, and for shaders that write their own `VSMain`, meshes are drawn whole. So are meshes made at run time, shadows and material previews. If the index list has no room for a mesh, that mesh is drawn whole too: nothing goes missing.

### Shaders

Surface shaders that write `EvaluateSurface` need nothing: the engine's generated entry points already load the instance transform. Older shaders that write `VSMain` themselves keep working as long as they go through `XGSurfaceVS(input)`, since `VSInput` carries `SV_InstanceID`.

A shader that writes its own vertex stage loads the transform with the helpers in `draw.common.hlsli` (included by `surface.common.hlsli`):

```hlsl
#include "surface.common.hlsli"

PSInput VSMain(VSInput input)
{
    XGDrawTransform transform = XGLoadTransform(input.instance);   // direct or instanced
    PSInput output;
    output.worldPos = XGTransformPoint(transform, input.pos);
    output.pos = XGClipPosition(output.worldPos);
    output.normal = XGTransformVector(transform, input.normal);
    output.uv = input.uv;
    output.col = float4(XGToLinear(input.col.rgb), input.col.a);
    return output;
}
```

`XGClipPosition` is `precise`, so the forward, G-buffer and shadow passes compute exactly the same depth for the same vertex. Use it instead of your own `mul` to avoid depth fighting between passes.

### Checking it

- **Frame panel, CPU:** the third mode next to List and Graph shows how long each stage, engine system, component type and data update takes on the main thread. Nothing is measured while it is closed. Render includes the wait for the display.
- **Frame panel, Threads:** what the main thread and every worker did in the last frame, and for which group. See [Frame Threads](xge-dispatch-graph.md#frame-threads).
- **Frame panel:** the **Draw calls** tile shows the draw calls of every view against the meshes they drew. Instancing works when the second number is much larger than the first.
- **Frame panel:** the **Culled** tile shows how many meshes weren't drawn, and whether the GPU or the CPU culled them. Its tooltip splits them into off screen and hidden behind others. Counts from the GPU arrive a few frames late.
- **`XG_RENDER_STATS=1`:** every 120 frames each view logs `N draws, M culled (H hidden behind others), C draw calls for I meshes, L lists culled on the GPU`.
- **`XG_RENDER_INSTANCE_TEST=<n>[,move]`:** the editor draws n cubes in three materials and logs the counts and frame times at frames 180 and 240. `move` bobs them so every instance uploads every frame.
- **`XG_RENDER_INSTANCING=0`:** one draw call per mesh, for comparing. Captures with and without it are pixel-identical. It also turns GPU culling off.
- **`XG_RENDER_GPU_CULLING=0`:** culls every list on the CPU. Add `XG_RENDER_LIST_ORDER=1` to compare pictures: the CPU then keeps the list order too, so surfaces at the same depth resolve the same way. **`XG_RENDER_GPU_CULLING_MIN=<n>`** changes the 256.
- **`XG_RENDER_OCCLUSION=0`:** turns occlusion culling off, and meshlets with it. Pictures with and without it are identical.
- **Frame panel:** the **Triangles** tile shows how many triangles of the meshes drawn by meshlet were drawn, of those in view.
- **View debug:** the **Meshlets** mode gives each meshlet its own colour. Meshes drawn whole show their lighting instead.
- **`XG_RENDER_MESHLETS=0`:** draws every mesh whole. Pictures with and without it are identical. **`XG_RENDER_MESHLETS_MIN=<n>`** and **`XG_RENDER_MESHLET_TRIANGLES=<n>`** change the 96 and the 3 million; set both to 1 to see meshlets on small models.

With SampleGame and 2,000 extra cubes, 11,298 meshes across the Scene, Game and mirror views take 71 draw calls instead of 11,298, and the CPU frame of a Debug build drops from 30 ms to 6.6 ms on DX12. With 20,000 cubes, GPU culling takes the CPU frame of a Debug build from 34 ms to 11.5 ms, at the same GPU cost.

With actors instead of test cubes, the player's CPU frame (Release, DX12) is 0.5 ms for 2,000 and for 20,000 still actors, and about 1 ms for both when 500 of them move.

Occlusion culling, with 20,000 boxes of 1,728 triangles at 1920x1080 (Debug build, RTX 3070 Ti, GPU time of the frame):

| Scene | DX12, off | DX12, on | Vulkan, off | Vulkan, on |
|---|---|---|---|---|
| Behind a wall | 4.39 ms | 0.14 ms | 4.81 ms | 0.15 ms |
| From above, nothing hidden | 5.69 ms | 5.75 ms | 6.10 ms | 6.15 ms |

Meshlets, against drawing whole meshes with occlusion culling on (same resolution, build and card, swaying camera):

| Scene | Triangles drawn | DX12, whole | DX12, meshlets | Vulkan, whole | Vulkan, meshlets |
|---|---|---|---|---|---|
| 12 meshes of 1 M triangles | 17% | 2.59 ms | 0.81 ms | 2.34 ms | 0.72 ms |
| 625 meshes of 19,600 triangles, from inside | 2% | 2.14 ms | 0.54 ms | 1.61 ms | 0.31 ms |
| The same, from above, nearly nothing hidden | 92% | 2.34 ms | 2.53 ms | 2.03 ms | 2.21 ms |

### Limits

- `Graphics.DrawMesh` draws are submitted again every frame, so their CPU cost still grows with their number. Actors with a Mesh Renderer or Archetype Driver only cost CPU time when they change.
- Occlusion culling only applies to lists the GPU culls (at least 256 draws, or enough triangles for meshlets). Meshes that aren't drawn by meshlet are drawn completely as soon as any part of their box may show.
- Meshlets cost about a tenth more GPU time where nearly nothing is hidden. Their index list takes 12 bytes per triangle in view, at most 256 MB per view, and every mesh that has them keeps about 7 bytes more per triangle.
- Per-instance data is the transform only. A per-instance colour or parameter needs its own material for now.

---

## Frame panel and debug views

![Frame panel, graph view](images/frame-panel-graph.png)

View > Tool Windows > Frame (or the Pipeline Editor's Frame Graph button) opens a read-only view of the last compiled frame:

- **Tiles**: frame rate, GPU and CPU frame time, passes (culled, recording chunks), draw calls against the meshes they drew, culled meshes, triangles drawn by meshlet, pipeline variants against the budget, transient VRAM (aliased against unaliased), graph cache hits and render textures.
- **List**: every pass grouped by view, with its owning feature and its GPU time. Select a pass for its accesses and barriers.
- **Graph**: the same frame as a graph of passes or of features, with chains laid out in rows and merges drawn as dashed edges. Selecting a node lights its upstream path; hovering an edge names both ends and the resources between them. **Export** writes a Graphviz `.dot` file to `Library/Debug/`.
- **Resources**: transient textures with their size and lifetime bars, and a viewer for any resource (channels, auto range).

![Frame panel, list view](images/frame-panel-list.png)

The Scene and Game panels have a view-debug popup: Lighting, Albedo, Normals, Roughness, Overdraw, False Color, Meshlets, Shadow Cascades, Ambient Occlusion, Wireframe, Lit Wireframe, Texture Density and Lit Edges modes, a luminance histogram, solo/without/before/after a feature, and an A/B split that compares two modes side by side. Ambient Occlusion shows how much ambient light corners and gaps leave: white is all of it, and everything is white without the feature in the pipeline. Wireframe draws the edges of every triangle, also those behind others; Lit Wireframe draws them over the lit frame, without the hidden ones; Lit Edges shows only the edges, in the colours of their materials and lights. Texture Density puts a coloured grid (A1 to H8, arrows up) on every surface: a cell is 128 texels of the material's first texture, or an eighth of the UV square without one, so even cell sizes mean even density. Tiling inside a surface shader isn't counted. **Grid** in the same popup hides the ground grid and the axis lines.

#### Density Analysis

**Density Analysis**, under Overlay in the same popup, finds textures that have more detail than their object needs. It works in every mode, Lit included, in the Scene and Game panels.

- **Boxes** go around objects whose texture is too dense, with a number and how many times over it is. Yellow is more than 2 times, red is 4 times or more. Objects that share a texture share its number, and everything else is dimmed.
- **Chart**: texels per pixel by distance. The line is what is expected at each distance, the band is half to twice that, and the dots are the objects.
- **List**: the worst first, with the texture's size now and the size that would fit. "Keep" means that another object in view needs the size.
- Point at a box or a row for the numbers. Click a row or a box to select the actor (in the Scene panel, click the box's label).

| Compare with | An object is too dense when it has more than twice |
|---|---|
| **Target** | the project's texels per metre: Project Settings > Rendering > **Texture Density Target**, 512 at first |
| **Neighbours** | the usual density of the objects around the same distance that use other textures. It needs at least 4 of them, otherwise the object isn't judged |

Only what is in view counts, and only the material's first texture. Tiling inside a surface shader isn't counted, and materials without a texture are left out. Open `Scenes/DensityTest` in SampleGame to try it.

---

## Diagnostics

| Variable | Effect |
|---|---|
| `XG_RENDER_STATS=1` | Logs CPU and GPU frame times, per-view draws and culls, and compile cache counts |
| `XG_RENDER_GRAPH_DUMP=1` | Logs graph recompiles with the reason and the pass list |
| `XG_RENDER_NO_ALIAS=1` | Turns transient aliasing off |
| `XG_RENDER_NO_GPU=1` | Ignores graphics cards, to see what a computer without one does |
| `XG_RENDER_PARALLEL=0`, `XG_RENDER_PARALLEL_CHUNKS=<n>` | Single-threaded recording, or a fixed chunk count |
| `XG_RENDER_GPU_CULLING=0`, `XG_RENDER_GPU_CULLING_MIN=<n>`, `XG_RENDER_LIST_ORDER=1` | Culls on the CPU, changes how long a list must be for the GPU, or keeps the CPU path in list order |
| `XG_RENDER_OCCLUSION=0` | Turns occlusion culling off |
| `XG_RENDER_MESHLETS=0`, `XG_RENDER_MESHLETS_MIN=<n>`, `XG_RENDER_MESHLET_TRIANGLES=<n>` | Draws every mesh whole, or changes how detailed meshes and views must be to draw by meshlet |
| `XG_RENDER_LIGHT_SHADOWS=<size>` | Size of the light shadow texture, 1024 to 8192, instead of the project's setting; 0 turns light shadows off |
| `XG_RENDER_LIGHT_SHADOWS_KEEP=0` | Draws every light shadow again each frame instead of keeping those that didn't change |
| `XG_RENDER_SOFT_SHADOWS=<n>` | How soft shadows are drawn, instead of the project's setting: 0 by quality tier, 1 Off, 2 PCSS 8, 3 PCSS 16, 4 O-PCF 8, 5 O-PCF 16 |
| `XG_RENDER_ANTI_ALIASING=<n>` | How edges are smoothed, instead of the project's setting: 0 by quality tier, 1 Off, 2 FXAA, 3 SMAA, 4 TAA |
| `XG_RENDER_SUN_SHADOWS_KEEP=0` | Draws the sun's whole shadow again each frame |
| `XG_RENDER_PIPELINE_CACHE=0`, `XG_RENDER_SYNC_PIPELINES=1` | No pipeline cache file, or compile material pipelines on the render thread |
| `XG_RENDER_FEATURES=0` | Skips every module feature |

GPU captures (PIX, RenderDoc) show named passes and named resources. The headless suite `tools/verify/xgRenderGraphVerify` checks the compiler, aliasing, shadow tiles, the compile cache, command streams, history, readbacks, mood zones and the asset formats without a GPU. `tools/verify/xgRenderDeviceVerify` checks compute-written buffers, indirect draws and GPU culling on the DX12 and Vulkan devices, and that every frame of a turning camera looks the same with and without occlusion culling and meshlets. It also compares light and sun shadows with rays traced on the CPU. `tools/verify/RenderParity.ps1` checks that the native exports, the C# `LibraryImport`s and the ABI struct sizes agree.

---

## Code map

| Piece | Where |
|---|---|
| RHI and backends | `xgRenderGraph/rhi/`, `xgRendererDX12/DX12Device.*`, `xgRendererVulkan/VulkanDevice.*` |
| Graph, executor, aliasing, cache, history, readback | `xgRenderGraph/graph/` |
| GPU scene, culling, light shadow tiles | `xgRenderGraph/scene/`, `xgShaders/src/cull.*.hlsl` |
| Base features and gaps | `xgRenderGraph/features/ForwardFeatures.cpp`, `ExternalFeatures.*`, `MoodZones.*` |
| Renderer ABI | `xgCore/public/xgRenderer.h`, `xgBase/public/xgRenderPass.h`, `xgRenderPass.hpp` |
| Engine side (pipelines, no-code features, mood zones, cameras) | `xgCore/RenderSceneSystemImpl.*`, `RenderPipelines.*`, `NoCodeFeatures.*` |
| C# API | `xgSharedKit.Managed/RenderFeatures.cs`, `RenderFeatureSettings.cs`, `RenderPipelineInfo.cs`, `Rendering.cs`, `RuntimeGeometry.cs` |
| Built-in shaders | `xgShaders/src/` (`pass.*.hlsl`, `scene.*.hlsl`), engine pass shader assets in `gameroot/engine/assets/shaders/` |
| Editor | `xgEditor.CoreCLR/editor/pipeline/`, `editor/frame/`, `editor/scene/ViewDebug.cs`, `SelectionOutline.cs` |
| Assets | `xgEditorKit.Managed/assets/PipelineAssets.cs`, `MoodAssets.cs`, `RenderTextureAssets.cs` |

---

## Future design

Not implemented yet:

- **Async compute and finer synchronisation:** a compute queue with overlap, DX12 Enhanced Barriers.
- **GPU-driven geometry:** optional mesh shaders, a visibility buffer and picking from ids.
- **Ray tracing:** acceleration structures, ray-query shadows, AO and reflections with denoisers, a temporal upscaler, and later a reference path tracer as a base pipeline.
- **Render textures:** 3D textures (a grading LUT), formats other than RGBA8 sRGB.
- **Editable graphs:** editing pipelines as node graphs, only if projects need more than gaps and slots.
