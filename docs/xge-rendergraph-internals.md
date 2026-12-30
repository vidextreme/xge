# XGE Render Graph: Internals

This is a reference for how the render graph works inside, for working on it rather than with it. It follows the code: the RHI contract, how the graph is built, compiled and executed, how features and pipelines sit on it, and the stores, caches and tooling around it. The user-level overview is [xge-rendergraph.md](xge-rendergraph.md).

Paths are relative to `xgEngine/`. Unless noted, types live in `xg::rg` (graph) or `xg::rhi` (device layer).

---

## 1. Map

```
xgCore (engine)                      xgRenderGraph (static lib, xgBase only)            backend DLL
-------------------------------      ---------------------------------------------      ----------------------
Engine::Run                          RendererCore : xg::Renderer                        xgRendererDX12
  RenderSceneSystemImpl::Submit  -->   RenderPipeline xg.Forward / xg.Deferred            DX12Device : rhi::Device
    RenderPipelines (.xrp)             ExternalFeatures (C ABI registry, gaps)          xgRendererVulkan
    NoCodeFeatures                     RenderGraph (declare, validate, cull, plan)        VulkanDevice : rhi::Device
  Renderer::Render()            -->    GraphExecutor (memory, barriers, recording)
                                       HistoryStore, ReadbackStore, GpuScene
```

| Area | Files |
|---|---|
| Device layer | `xgRenderGraph/rhi/xgRHI.h`, `rhi/HandlePool.h` |
| Graph | `graph/RenderGraph.*`, `graph/GraphExecutor.*`, `graph/TransientAliasing.*`, `graph/CommandStream.*` |
| Pipeline model | `graph/RenderPipeline.*`, `graph/Blackboard.h` |
| Stores | `graph/HistoryStore.*`, `graph/ReadbackStore.*`, `graph/PipelineVariants.h` |
| Scene data | `graph/DrawSource.*`, `scene/GpuScene.*`, `scene/GpuCulling.*` |
| Renderer | `RendererCore.*`, `features/RenderResources.h` |
| Built-in features | `features/ForwardFeatures.cpp` |
| Module features | `features/ExternalFeatures.*`, `features/MoodZones.*`, `features/StageCut.h`, `xgBase/public/xgRenderPass.h` (+ `.hpp`) |
| Engine side | `xgCore/RenderSceneSystemImpl.*`, `xgCore/RenderPipelines.*`, `xgCore/NoCodeFeatures.*` |
| Checks | `tools/verify/xgRenderGraphVerify` (compiles the graph sources directly, no GPU), `tools/verify/xgRenderDeviceVerify` (both devices on a GPU, no engine) |

`xgRenderGraph` links xgBase only and has no precompiled header. The backends contain nothing but a `rhi::Device` and a factory; everything above the device is shared.

---

## 2. Where a frame starts

`Engine::Run` (`xgCore/xgEngine.cpp`), after the modules and actors update:

1. `TransformSystem::Update`.
2. The archetype drive system and the mesh render system update the draws of the elements that changed in the engine's `SceneDrawList`, which sends the renderer only those (`UpdateSceneDraws`, section 15).
3. `LightSystemImpl::Update` (`SetSceneLights`).
4. `RenderSceneSystemImpl::Submit`:
   - `NoCodeFeatures::Collect` releases shader/material resources nobody asked for lately.
   - `RenderPipelines::Update` keeps the renderer's feature registry in step with the assigned `.xrp` pipelines (section 17).
   - The sun's shadow (`SetSceneEnvironment` with `SceneEnvironmentFlags::SunOnly`; the look comes from the moods), cameras (`SetSceneCameras`), render texture camera bindings (`SetRenderTargetCamera`), Mood Zones (`SetSceneMoodZones`) and debug lines (`SubmitDebugDraw`) are pushed, each only when it changed or was non-empty last time.
5. `Renderer::Render()`: everything in this document.
6. `RenderSceneSystemImpl::ReadStats` copies `RenderStats` for scripts.

The UI host submits the main window's draw list during the module update (`SubmitUI` only stores it). Secondary OS windows are different: `SubmitUISurface` stores the list **and draws that surface right away** with its own graph (`DrawSurface(surface, false)`: no render views, only the UI pass). Render views are only ever built inside the main window's graph.

---

## 3. The RHI contract (`rhi/xgRHI.h`)

The graph never touches D3D12 or Vulkan. What it relies on:

**Constants.** `FramesInFlight = 2`, `MaxColorTargets = 4`, `PushConstantBytes = 128`, per-draw constants up to 256 bytes, pass constants up to 1024 bytes, `MaxStorageTextures = 256`, `MaxTimestamps = 1024`. Readback rows are aligned to 256 bytes (`ReadbackPitch`), placed resources to 512.

**Handles.** Every handle is a `uint32_t` from a `HandlePool<T>`: `Id = generation << 20 | (index + 1)`. Entries live in fixed blocks that never move, so `Get` is safe on recording threads while the render thread adds or removes other entries. A stale handle fails the generation check instead of aliasing a new object. `Destroy*` is deferred: the object is retired with the current frame's signal value and freed once the GPU has passed it.

**Binding model.** One pipeline layout for everything:

| What | Vulkan | DX12 |
|---|---|---|
| Push constants (128 B) | push constant range | b0, 32 root constants |
| Per-draw constants (`SetConstants`, 256 B) | set 1 binding 0, dynamic UBO | b1 root CBV |
| Pass constants (`SetPassConstants`, 1024 B) | set 1 binding 1, dynamic UBO | b2 root CBV |
| Sampled textures | set 0 binding 0, bindless array | t0 space1, unbounded table |
| Samplers | 3 immutable (0 clamp, 1 wrap, 2 wrap with 16x anisotropic filtering, used by Texture Density) | s0 space1 |
| Storage textures | set 0 binding 2 | u0 space2 |
| Raw buffers (`ByteAddressBuffer XGBuffers[]`) | set 0 binding 3, `STORAGE_BUFFER` array | t0 space3, unbounded table |
| Writable raw buffers (`RWByteAddressBuffer XGRWBuffers[]`) | the same binding | u0 space3, unbounded table |

Constants are carved out of the frame's linear upload arena, so a draw's constants never change under a frame in flight. Every texture created with `TextureUsage::Sampled` gets a bindless index (`Device::BindlessIndex`); storage-capable textures get a storage index. Every `BufferUsage::Storage` buffer (the GPU scene, the frame's upload arena) gets a raw buffer index (`Device::BufferIndex`, up to `MaxBindlessBuffers` = 1024), so shaders read it as `XGBuffers[index].Load(byteOffset)`; `BufferState::ShaderRead` is the state shaders read it in. A device buffer created with `BufferUsage::StorageWrite` (which includes `Storage`) can also be written by compute shaders at the same index, as `XGRWBuffers[index]`, in `BufferState::Storage`. `xgShaders/include/buffer.common.hlsli` declares both arrays; a shader uses one of the two for a buffer, never both.

**Indirect draws.** `CommandList::DrawIndexedIndirect(arguments, offset)` is one `DrawIndexed` whose `DrawIndexedArguments` (20 bytes, `FirstInstance` stays 0) the GPU reads from a buffer with `BufferUsage::Indirect` in `BufferState::Indirect`. `Capabilities::IndirectDraw` says whether the device can do it.

**States and barriers.** Barriers are explicit: `TextureState` is one of `Undefined, ShaderRead, ColorTarget, DepthTarget, CopySrc, CopyDst, Storage`; buffers have their own `BufferState`. `Storage` to `Storage` is a write-after-write barrier between two dispatches, for both. DX12 buffers fall back to the common state after each `ExecuteCommandLists`, so `Submit` executes a command list that writes device buffers by itself. `TextureBarrier(texture, before, after, discard)`; `discard` lets the backend drop the contents. `AliasTexture(texture, before, after)` is the barrier for a placed texture taking over memory another placed texture used (DX12: aliasing barrier plus `DiscardResource` for render/depth targets; Vulkan: a transition from `UNDEFINED` after `ALL_COMMANDS`).

**Placed memory.** `GetTextureMemory(desc, requirements)` (size, alignment, memory type bits), `CreateHeap(size, typeBits)`, `CreatePlacedTexture(desc, heap, offset)`. `Capabilities::PlacedTextures` says whether the device can do it (DX12 needs heap tier 2).

**Timestamps.** `CommandList::WriteTimestamp()` returns a slot in the current frame's query range; `Device::ReadTimestamps(frame, ticks, ticksPerMs)` returns the ticks of the frame the device most recently finished (DX12 resolves at `EndFrame` and reads after the fence wait; Vulkan uses a host-reset pool read after the timeline wait).

**Frames.** `BeginCommands()` hands out a command list for the current frame context (any number of them; Vulkan has a command pool per list). `Submit(lists, count, surface)` submits in order and presents. `EndFrame()` signals and moves to the next context, waiting for the one it reuses. `UploadCommands()` is a lazily opened list flushed before the frame's submit; it's the only place outside the executor that records barriers.

**Threading.** Pipeline creation is thread-safe in both devices. Command lists may record in parallel, one thread per list. `AllocateTransient` locks.

**Pipeline cache.** `LoadPipelineCache(blob)`, `SavePipelineCache(blob)`, `PipelineCacheCounts(hits, misses)`, `Capabilities::PipelineCacheName` (backend plus adapter; part of the cache file's identity).

---

## 4. The graph's data model (`graph/RenderGraph.h`)

A `RenderGraph` is rebuilt every frame. `Reset(renderWidth, renderHeight)` clears the passes and resources but keeps allocations and the compile cache.

### Resources

Every resource is an entry in `TextureResources()` or `BufferResources()`. A reference to one is versioned:

```cpp
struct TextureRef { uint32_t Index; uint32_t Version; };   // Index UINT32_MAX = none
```

Each write produces a new version: `LatestVersion` goes up by one and the writer gets `{Index, LatestVersion}` back. A pass that writes takes the version it read and returns the next one, so the version chain is the dependency chain. Writing a version that isn't the latest is an error, which is what keeps two features from silently writing the same texture in parallel branches.

Kinds of texture:

| Kind | Made by | Memory | States |
|---|---|---|---|
| Imported | `ImportTexture(name, handle, w, h, format, initial, final)` | the caller's | starts in `initial`, ends in `final` |
| Surface | `ImportSurface(name, surface, w, h, format)` | the swapchain | handled by the backend; colour attachment only |
| Transient | `CreateTexture(TextureInfo)` or `PassBuilder::CreateTexture` | the executor's | starts `Undefined`, nothing kept |

`TextureInfo` holds the name, format, optional `TargetFormat` (an sRGB render-target view of a UNORM texture), mip count and the size: `SizeMode::Absolute` (`Width`/`Height`) or `SizeMode::RenderRelative` (`Scale` times the render size given to `Reset`, rounded with `lround`). The texture's `Usage` isn't declared: validation accumulates it from how passes use the texture.

Buffers are always imported (`ImportBuffer(name, handle, size, initial, final)`); they carry versions the same way.

### Passes

`AddPass(name, type)` returns a `PassBuilder`. A pass has:

| Field | Meaning |
|---|---|
| `Name` | GPU event name, Frame panel row |
| `Group` | outer GPU event; also a merge boundary |
| `Type` | `Raster`, `Compute` or `Copy` |
| `SideEffect` | never culled (`PassBuilder::SideEffect()`) |
| `Owner` | the module that added it (external features) |
| `Feature` / `FeatureId` | the base feature (`RenderGraph::SetFeature`, set by `RenderPipeline`) or the feature instance (`PassBuilder::SetFeature`) |
| `MainThread` | must record on the render thread (`SetMainThread`) |
| `Textures` / `Buffers` | the uses |
| `Execute` | `std::function<void(PassContext&)>` |

`PassBuilder` declares the uses:

| Call | Access | State | Notes |
|---|---|---|---|
| `Read(tex)` | `ShaderRead` | `ShaderRead` | bindless sampling |
| `Read(tex, CopySrc)` | `CopySrc` | `CopySrc` | |
| `WriteColor(tex, load, clear, store)` | `ColorWrite` slot 0.. | `ColorTarget` | returns the new version |
| `WriteDepth(tex, load, clear, store)` | `DepthWrite` | `DepthTarget` | |
| `ReadDepth(tex)` | `DepthRead` | `DepthTarget` | attachment, no write, no new version |
| `CopyTo(tex)` | `CopyDst` | `CopyDst` | |
| `WriteStorage(tex, load)` | `StorageWrite` | `Storage` | compute passes, transients only |
| `Read(buf, access)` / `Write(buf, access)` | buffer accesses | `BufferState` | `Write` takes `CopyDst` or `StorageWrite` (compute passes; what isn't written keeps its contents) |

`StateOf(access)` maps accesses to RHI states. A use stores the resource index, the version it touches, the access, load/store ops, the colour slot and the clear value.

### PassContext

What an execute lambda sees at record time: `Commands()`, `Texture(ref)` and `Buffer(ref)` (physical handles), `BindlessIndex(ref)`, `StorageIndex(ref)`, and `Width()`/`Height()` (the render area of the pass's attachments; for compute passes, the size of the first storage write). Refs are resolved through the executor's physical table, so the same lambda works whether the texture was pooled, placed or imported.

### Checkpoints

`Save()` returns a `Checkpoint` (pass count, resource counts, error count and every resource's `LatestVersion`); `Restore(cp)` truncates back to it. It's how a failed external feature, or the resource viewer's extra passes, are removed without leaving dangling versions.

---

## 5. Compile

`Compile()` turns the declared graph into a `CompiledGraph`:

```cpp
struct CompiledGraph {
    bool Valid;
    uint64_t Hash;
    std::vector<uint32_t> Order;                 // live passes, declaration order
    std::vector<bool> Culled;                    // per declared pass
    std::vector<std::vector<Barrier>> Before;    // per Order entry
    std::vector<Barrier> After;                  // final transitions of imports
};
```

The steps, in order:

### 5.1 ResolveSizes

Render-relative transients get their pixel size from the render size. Absolute ones keep theirs.

### 5.2 Validate

Errors are collected (`Error(...)`) rather than stopping at the first, and `Dump()` prints them with the pass list. Rules:

- A pass may not use the same resource twice.
- Writes must be sequential: the version written must be exactly `LatestVersion` at that point of the declaration.
- Reads must be of a version that exists at that point: no stale reads of a version a later write in an earlier pass replaced, no forward reads of a version not written yet.
- `Load` on a colour/depth write, or `CopyDst` (a partial overwrite), of a transient that was never written before is an error: there is nothing to load.
- Surfaces may only be colour attachments.
- Attachments (`ColorWrite`, `DepthWrite`, `DepthRead`) only in raster passes; a raster pass must have at least one; all attachments of a pass must be the same size; at most 8 colour slots and one depth. (The executor only wires slots below `rhi::MaxColorTargets`, 4.)
- `StorageWrite` only in compute passes, only on transients, and not on sRGB, D32 or BC formats.
- Buffer uses get the same version checks. `StorageWrite` only in compute passes. A pass may read a buffer twice only with the same access.
- Each texture's `Usage` is the union of what its uses need (Sampled, ColorTarget, DepthTarget, Storage, CopySrc, CopyDst).

A graph with errors compiles to `Valid = false`; `RendererCore` logs the dump once (`_reportedGraphError`) and fails the frame.

### 5.3 StructureHash

FNV-1a over everything that decides the compiled result: the render size; per texture its info, size, imported/surface flags and initial/final states; per buffer its size and states; per pass its name, type and side-effect flag, and every use (resource, version, access, load, store, slot). Execute lambdas, clear colours and constant data are **not** hashed: they change every frame without changing the plan.

### 5.4 Compile cache

If the hash equals the previous compile's, the previous `CompiledGraph` is reused. Otherwise an LRU of the last `CacheCapacity = 8` compiled results is searched; the editor alternates between a few structures (a panel opening, a profile kicking in), so this turns most changes into hits. Counters: `CacheHits()`, `CacheMisses()`, `FromCache()` (this frame reused one), `Recompiled()` and `RecompileReason()`: `"first build"`, `"structure changed"`, `"previous build failed"`, `"invalid graph"`.

### 5.5 Cull

A backward walk over the declared passes. A pass is **live** when any of these hold:

- it has `SideEffect`;
- it writes an imported texture (the result leaves the graph);
- it writes a version some live pass needs;
- it writes any buffer (buffers are always imported).

A live pass marks every version it reads as needed, and when it writes with `Load` or `CopyDst`, also the version before its write (it reads the old contents). `Order` is the live passes in declaration order. There's no reordering: declaration order is the execution order, which keeps feature authoring predictable and makes merging and chunking simple.

A consequence worth remembering: a feature that writes a transient nobody reads disappears entirely, including its execute callback. Render textures nobody samples (section 11.3) and shadow maps of views that draw nothing are dropped this way.

### 5.6 PlanBarriers

A forward walk over `Order`, tracking each resource's current state. Start states: `Initial` for imports, `Undefined` for transients. For each use:

- **State change** → a barrier `Before → After`. `Discard` is set when the previous contents don't matter: the use overwrites (a write whose load op isn't `Load`) or the previous state is `Undefined`.
- **Same writable state again** (two passes writing `ColorTarget` in a row) → a write-after-write barrier with `Before == After`. On DX12 it is a UAV/WAW-style sync point; it also tells the executor where render passes may merge.
- **Surfaces** get no barriers; the backend transitions the swapchain at acquire and present.
- **Buffers** get a barrier on a state change, and always before `CopyDst`.

`After` holds the final transitions: every imported, non-surface texture whose `Final` isn't `Undefined` is moved there from wherever it ended.

### 5.7 Lifetimes

`FirstPass`/`LastPass` per resource, as indices into `Order`, used by the executor's pool release and the aliasing planner.

---

## 6. Execute (`graph/GraphExecutor.*`)

`GraphExecutor` is the only code that turns the plan into commands (plus the upload list). `Execute(graph, commands)` records everything into one list; `Execute(graph, commands, lists)` may split it and returns every list to submit, in order.

### 6.1 Prepare (render thread)

`Prepare` builds a physical plan:

**Physical table.** `_physical[i]` is the RHI handle of texture *i*: imports copy theirs; transients get one from the aliasing layout or the pool.

**Merging.** For each pass in order, `Merge` is true when the pass continues the previous one's render pass:

- both are `Raster`, same `Group`;
- same attachments (same resource per colour slot, same depth);
- the pass loads every attachment it writes (`LoadsEverything`: no clear, no don't-care);
- every barrier planned before it is a write-after-write texture barrier without discard (`OnlyWriteAfterWrite`).

Merged passes record no barriers of their own and don't begin a new render pass. In practice `View.Scene`, `View.Materials`, `View.Lit` and the like collapse into one render pass on the view's colour and depth.

**Transients without aliasing (pool).** `Acquire(texture)` looks for a free pool entry with the same width, height, format, target format, mips and usage; otherwise creates one. Entries are released when the pass that's a texture's `LastPass` has been prepared, so a later transient of the same description in the same frame reuses it. The pool survives frames; `EndFrame` destroys entries unused for `PoolKeepFrames = 120` frames. A pooled texture's real state is remembered per entry: when the plan says `Undefined → X`, the executor substitutes the entry's last state as `Before` and sets `Discard`.

**Transients with aliasing.** See 6.4.

**Barriers.** Planned barriers become `PlannedBarrier { Kind (Texture, Buffer, Alias), Discard, Handle, Before, After }`. For a placed texture whose plan starts from `Undefined`, the first barrier becomes an `Alias` barrier from the placed slot's last known state: it takes the memory over from whatever lived there before. Barrier counts per pass go to `LastBarriers()`.

**Render pass descriptions.** For a raster pass: slot 0 goes to `RenderPassDesc::Color` (with the surface, if any, and the size), slots 1..3 to `Extra[slot - 1]` (`ExtraCount` = highest slot), depth to `Depth` (a `DepthRead` forces `Load`). Load ops and clears come from the first pass of a merged run; **store ops come from the last** pass of the run, found by scanning forward over `Merge`. The render area is the colour size, else the depth size.

**After barriers.** The final transitions are planned last and recorded at the end of the last chunk.

### 6.2 Chunks

`PlanChunks(parallel)`:

- Not parallel, or no job workers, or `MinPasses == 0` → one chunk.
- `ParallelSettings::Forced > 0` → that many (tests and `XG_RENDER_PARALLEL_CHUNKS`).
- Otherwise `wanted = min(MaxChunks (8), passes / MinPasses (6), workers + 1)`.

Boundaries are placed at `count * k / wanted`, then pushed forward past any merged pass: **a chunk boundary never falls inside a merged render pass**, because a render pass can't span command lists. `LastChunks()` exposes the ranges.

### 6.3 Encode and record

With more than one chunk, `Encode` first runs every `MainThread` pass's execute on the render thread into a `CommandStream` (section 9). External feature passes are marked `MainThread`, because module callbacks (managed code especially) can't be trusted to run on job workers.

Recording: chunk 0 goes into the caller's list, the others into lists from `BeginCommands`. A heap-allocated `RecordWork` holds an atomic `Next`/`Done` counter and a reference count; up to `min(chunks - 1, workers)` jobs are scheduled on `JobQueue::Worker`, and the render thread drains chunks too, then spins (`yield`) until all are done. The reference count lets a late job finish safely after the render thread moved on.

`RecordChunk` per pass:

1. `WriteTimestamp()` before the pass (slot stored per `Order` index), if timestamps are supported.
2. End the open render pass unless this pass merges.
3. On a group change, close the render pass and the group event, open the new group's `BeginEvent`.
4. Record the pass's barriers (unless merged).
5. Raster: begin the render pass if none is open; set viewport and scissor to the render area.
6. `BeginEvent(pass.Name)`, then replay the pass's stream or call its execute, `EndEvent`.

The last chunk writes the closing timestamp and the `After` barriers.

`ExecuteStats`: passes, render passes, barriers, transients created/placed, transient vs placed bytes, `LayoutCached`, chunks, distinct recording threads (by hashed thread id), encoded passes, `RecordMs`.

### 6.4 Transient aliasing

On when the device has placed textures and `XG_RENDER_NO_ALIAS` isn't set (`SetAliasing`; toggling it releases everything).

**Layouts.** A layout is computed once per structure hash and cached (`MaxLayouts = 16`, oldest evicted, dropped after 120 unused frames; `LayoutHits`/`LayoutMisses`). For each transient that is live, with valid memory requirements (`RequirementOf` caches `GetTextureMemory` per description), it makes an `AliasRequest { Size, Alignment, TypeBits, First, Last }`. `Last` is widened to the end of the merged render pass the texture's last use is in (`blockEnd`): memory can't be handed over in the middle of a render pass.

**Planner (`PlanAliasing`).** Greedy first fit:

1. Sort requests by size, largest first (ties by first use; stable).
2. Each request goes into the heap of its memory type (one virtual heap per distinct `TypeBits`).
3. Collect the byte ranges of already placed requests in that heap whose lifetimes overlap (`a.First <= b.Last && b.First <= a.Last`), sorted by offset.
4. Walk the gaps from offset 0: take the first aligned gap that fits, else go past the end.
5. The heap's size is the largest `offset + size`.

`RequestedBytes` (sum of sizes) vs `PlacedBytes` (sum of heap sizes) is the saving shown in logs and the Frame panel.

**Real heaps.** `EnsureHeap(typeBits, size)`: an existing heap of that type that's big enough is used (and its `Peak` updated); a smaller one is destroyed (with its placed textures) and replaced by one of `max(size, 1.5 × old)`, rounded up to 1 MB. Every 120 frames, a heap whose peak need stayed under half its size (minus 1 MB of slack) is destroyed; otherwise its peak resets.

**Placed textures.** `FindPlaced(desc, heap, offset)` reuses a placed texture with the same description at the same place, else creates one. They survive frames, so a steady frame creates nothing; unused ones go after 120 frames. Transients the layout couldn't place (invalid requirements, heap creation failure) fall back to the pool in the same frame.

### 6.5 EndFrame

Ages the pool, placed textures and layouts (120 frames), and every 120th frame checks heap shrinking. Called once per `Render()`, after all surfaces.

---

## 7. Command streams (`graph/CommandStream.*`)

A `CommandStream` is an `rhi::CommandList` that stores commands as bytes: an `Op` byte followed by the trivially copyable arguments (variable data like push constants is appended raw). `Replay(commands)` decodes them into a real list on any thread.

Caveats built into the type:
- `WriteTimestamp` returns `UINT32_MAX` and isn't stored (the executor writes timestamps itself, outside the stream).
- `SetConstants`/`SetPassConstants` always succeed while encoding; the replay ignores what the real list returns. Arena exhaustion inside a replayed pass is therefore silent.
- Handles are stored as ids, so a resource destroyed between encode and replay would fail the generation check; both happen within one `Execute`, so this doesn't occur.

Streams are kept in `_streams` and reused (`Clear` keeps capacity).

---

## 8. Pipelines, features and blackboards

### 8.1 RenderPipeline (`graph/RenderPipeline.*`)

A `RenderPipeline` is an ordered list of `RenderFeature`s. A feature has a name, a scope, a mask of view kinds, a minimum quality tier and an enabled flag:

| Scope | Called | Gets |
|---|---|---|
| `BeforeViews` | once per graph, before views | `FrameSetup { Graph, Frame board }` |
| `View` | once per view | `ViewSetup { Graph, Frame board, View board, Kind, DisabledFeatures }` |
| `AfterViews` | once per graph, after views | `FrameSetup` |

`SetupView` skips a feature that is disabled, above the pipeline's tier, doesn't accept the view's kind, or whose index (< 64) is set in `DisabledFeatures`. Around each call the pipeline sets `RenderGraph::SetFeature(name)`, so every pass the feature adds is tagged with it (Frame panel, stage cuts, frame graph).

`ViewKind` is `Scene, Game, Preview, Thumbnail` (bits 0..3). `QualityTier` is `Low, Medium, High`.

`AddFullscreenPass(graph, name, group, target, inputs, count, pipeline, constants, size)` is the shared helper: reads the inputs, writes the target with `Load`, binds the pipeline, pushes the constants and draws 3 vertices.

### 8.2 Blackboard (`graph/Blackboard.h`)

A typed bag, one entry per C++ type, keyed by the address of a function-local static (no RTTI). `Add<T>()` creates or resets, `Find<T>()` may return null, `Get<T>()` finds or adds. `RendererCore` owns one frame board and one board per view slot, cleared before use.

Entries in use:

| Type | Board | Content |
|---|---|---|
| `FrameData` | frame | surface, surface format, backbuffer ref, `ViewColors` (view id → colour ref drawn or imported in this graph) |
| `FrameLightShadows` | frame | light shadow atlas ref, the buffer of its tiles, and per world (and hidden-actor setting, when it matters) the tile of each light |
| `ViewData` | view | `RenderViewState*`, kind, view-projection, GPU event group name |
| `ViewResources` | view | `Color` (latest colour version), `Depth`, `Output` (the view's persistent sRGB texture) |
| `SunPlan` | view | the parts of the sun's cascades to draw this frame, their matrices and culled lists |
| `ViewShadow` | view | sun shadow map ref, the sun's axes, center, count and tile size of its cascades, light index |
| `ViewGBuffer` | view | albedo, normal, material refs (deferred) |
| `ExternalSlots` | view | entries published by module features (`name → ref`) |

The convention that makes features composable: **`ViewResources::Color`/`Depth` always hold the latest version**. A feature that writes them stores the returned ref back; the next feature reads it from the board.

### 8.3 The base pipelines

`AddForwardFeatures` (`xg.Forward`) and `AddDeferredFeatures` (`xg.Deferred`) in `ForwardFeatures.cpp`:

```
xg.Forward                         xg.Deferred
-----------                        -----------
View.Cull                          View.Cull
View.Shadow                        View.Shadow
View.Clear                         View.Clear
View.Depth       (for the gap)     View.Lit
View.Occlusion.*                   View.GBuffer
View.Depth.Late                    View.Occlusion.*
Gap.BeforeLighting                 View.GBuffer.Late
View.Lit                           Gap.BeforeLighting
View.Materials   (Forward)         View.DeferredLighting
View.Scene       (Forward)         View.BounceLight.*
View.Surfaces    (for the bounce)  View.Materials   (ForwardOnly)
View.BounceLight.*                 View.Scene       (ForwardOnly)
--- AddPostFeatures (both) ---
View.Velocity, .Moved              motion since the last frame (only when read)
Gap.AfterOpaque                    HDR colour
View.TemporalAA                    TAA, before world UI and the next gap
Gap.BeforePost                     HDR colour
View.OutputTransform               HDR -> view's sRGB texture
View.AntiAliasing.*                edge filter, into the view's own texture
Gap.AfterPost                      sRGB colour
View.Grid
View.DebugLines
Gap.Overlay
UI                                 (AfterViews: the surface)
```

`RendererCore` keeps both pipelines; `_pipeline` (forward) also runs the frame-scoped features (`UI`). `_viewBases[kind]` picks per view kind (set by `SetRenderBasePipeline`, from the `.xrp` `base`).

---

## 9. RendererCore: the frame

### 9.1 Initialize

Reads `XG_RENDER_STATS`, `XG_RENDER_GRAPH_DUMP`; initializes the device (requires bindless); takes the job system when it has workers; `_syncPipelines` when there are none or `XG_RENDER_SYNC_PIPELINES`; sets the pipeline budget (`XG_RENDER_PIPELINE_BUDGET` or 512); loads the pipeline cache; creates the executor (aliasing, parallel settings), the history, readback and cull buffer stores; reserves 512 texture slots; creates the main surface, the built-in pipelines and both base pipelines; sets the GPU culling threshold (`RenderResources::CullThreshold`, off without `IndirectDraw` or the compute pipelines); logs one line with the adapter, frames in flight, aliasing and recording mode.

### 9.2 Render()

```
Render()
  CollectPipelines()            install finished async material pipelines
  WaitPreviewPipelines()        block if a Preview view draws a material still compiling
  _external.BeginFrame(n)
  DrawSurface(_main, true)      acquire, BuildAndExecute, Submit
  _gpuScene.Update(...)         diffed instance upload (upload list)
  LogTransientHeaps()
  _executor->EndFrame()         pool / placed / layout aging, heap shrink
  _history->EndFrame()          swap history pairs
  _cullBuffers->EndFrame()      free cull buffers unused for 240 frames
  _device->EndFrame()           signal, advance, wait for the reused context
  _readbacks->Harvest()         unpack copies the GPU finished
  release the resource viewer after 120 unasked frames
  ResolveTimestamps()           per-pass GPU times into the snapshot
  LogFrameStats(), UpdateLastStats()
  budget crossing warning, pipeline cache save after 300 quiet frames
```

A failed main surface draw sets `_failed`, after which the renderer does nothing (and `SupportsSurfaces()` reports false).

### 9.3 BuildAndExecute

```
graph.Reset(width, height)
frame board: FrameData { surface, format, Backbuffer = ImportSurface(...) }
if render views: PlanRenderTargets(), ResolveViewCamera(every active view)
_pipeline.SetupFrame(BeforeViews)                   LightShadows
if render views:
    SetupView(i) for every render texture view      (first, so readers find their colour)
    SetupView(i) for every other view
_pipeline.SetupFrame(AfterViews)                    UI pass
graph.Compile()                                      fail -> log dump once, frame fails
dump logs (XG_RENDER_GRAPH_DUMP): cache reuse, recompile reason + dump
main window: AddInspectPasses(graph)                 resource viewer (recompiles)
_executor->Execute(graph, commands, lists)
main window: keep ExecuteStats, timestamp slots; CaptureFrame if the Frame panel asked within 120 frames
```

### 9.4 SetupView

For view *i*: reset drawn/culled counts; skip if not `Active` or `ResolveViewCamera` fails; `UpdateHistory`; build `ViewData` (kind from `KindOf`, view-projection from `ViewProjectionLH`, group "Render View N (WxH)" or "Render Texture N (WxH)"); run the kind's base pipeline; if it produced `ViewResources`, record `{view id, Color}` in `FrameData::ViewColors`.

`KindOf(view)`, since the ABI doesn't carry kinds yet:
- a render texture → `Game`;
- `World != 0` or `HideTestScene` → `Preview`;
- `UseMainCamera` → `Game`;
- else `Scene`.

`ResolveViewCamera`: views use their own camera unless they're render textures (camera of `CameraActor`) or `UseMainCamera` (the scene camera flagged Main). The FOV is converted when the camera's axis is horizontal; `NoClear` comes from the camera. A render texture whose camera is missing returns false and isn't drawn.

### 9.5 View history invalidation

`UpdateHistory` keeps a per-view `ViewHistory` (separate from `HistoryStore`): it is invalidated on creation, resize, orthographic size change, or a camera cut (eye or target moving more than 5 units in one frame, or an FOV or orthographic size more than 1.25 times larger or smaller). Temporal features check it before trusting their history.

### 9.6 Render textures (`PlanRenderTargets`)

Render textures are internal render views with `Target` set (max 32). Before any view is set up:

1. Every non-target view is `Active`.
2. For every view, `ReadTargets` = the render textures its materials sample (scene draws when it shows them, honouring `HideEditorHidden`, plus its material draws), excluding itself.
3. A target with a bound camera is `Active` when the UI of any surface shows it, its update mode is `EveryFrame`, or it's `Once` and never rendered.
4. Fixed point: any target read by an active view becomes active (with its camera), repeated until nothing changes.

Targets are set up first. When a reader's surface pass is added (`AddViewPass` with `lit`), it declares a `Read` of each target colour found in `ViewColors`, so the graph orders and culls them correctly. A view that samples itself gets the white texture (`SampledTexture`). `RenderStats::RenderTargets`/`RenderTargetsSkipped` count both outcomes.

---

## 10. The built-in features

All in `features/ForwardFeatures.cpp`.

**LightShadows.** Before all views (`LightShadowFeature`, `scene/ShadowAtlas.*`): the shadow maps of casting point and spot lights (`SceneLight::Direction[3]` set by `LightSystemImpl`). Render targets are planned and view cameras resolved before it, since it goes through every active lit view.

1. Lights the view can see are collected per world. Views that hide editor-hidden actors get tiles of their own only when something is hidden (`LightShadowSet::EveryView`). `PixelsOnScreen` of the light's bounding sphere, the largest of all views, gives the size (`ShadowTileSize`, with slack against `ShadowAtlas::LastSizes`).
2. `PlaceShadowTiles` places the tiles, power-of-two sizes from large to small in Morton order, so they never overlap; when they don't fit, sizes shrink.
3. A spot up to 120 degrees wide has one view along its cone (`BuildSpotShadow`). Point lights and wider spots have six views of 90 degrees along the world axes (`BuildCubeShadow`); `ShadowFacesOf` says which are drawn. Their tiles share a `ShadowTile::Group`, so they always have the same size. Each view is a bit wider than what it covers: `ShadowTileBorder` texels all around keep the 3x3 filter inside the tile. A point light with `ShadowProjection::DualParaboloid` (`Direction[3]` = 2) has two curved views instead, along +Y and -Y (`BuildCurvedShadow`), with twice the edge of cube tiles so that a texel has the same angle. `shaders::LightShadowTile` (matrix, place, normal offset per metre) goes into the frame's upload memory.
4. A tile keeps its place while it keeps its size (`ShadowTile::HeldSize`); new ones take free room, and only when there is none everything is placed again.
5. `FindChanges` decides which tiles are drawn: those whose place or matrix differs from what the atlas holds (`HeldTile`), and those a changed caster touches (`TouchesShadow`, the box test of the culling). The changes come from `GpuScene`, which compares changed draws anyway and notes the bounds before and after (`CasterChanges`) while a light of the world casts (`TrackCasters`). A draw also counts as changed when its mesh's buffers or its shadow pipeline did (`CasterPipeline`); `RenderResources::MeshVersion` and `CasterVersion` make it look at every draw again. **Anything new that changes what a draw puts into a shadow map must reach one of these**, or shadows go stale.
6. `LightShadows.Cull.*` culls the casters of those tiles for binned lists, with the shaders of `View.Cull`. `LightShadows.Atlas` clears them (`CommandList::ClearDepth`, or the whole atlas when all are drawn) and draws each with its viewport and scissor (`RecordShadowCasters`, shared with `View.Shadow`). Without any, neither pass exists. A tile counts as drawn once the pass was recorded (`ShadowAtlas::Recorded`).

Lit passes find their set in `ReadShadows` and declare the atlas read. `LightDirection.w` of the pass constants is the light's tile + 1 (0: none), negative for the first of six, `CurvedShadowTiles` more for the first of two curved ones, `Debug.yzw` the atlas, the tile buffer and its offset; `XGLightShadow` in `lighting.common.hlsli` does the lookup. It picks one of the six by the biased position, not the surface's own, so the filter stays inside that tile at the seams.

A curved tile's matrix takes a world position to the half sphere's axes over the light's range. Its last column can't come from a flat view: where the tile starts, 0, 0 and minus the share of the tile inside its border. `XGShadowVS` and `scene.shadow.hlsl` (`XGShadowClipPosition`), `BuildCullPlanes` (the box around the half sphere) and `OutsideView` recognize it (`IsCurvedShadow`, `XGIsCurvedShadow`), so one shadow vertex stage and one pipeline do both kinds. The vertex stage bends the position (`XGCurvedShadowPlace` in `shadow.common.hlsli`, which the lookup uses too) and cuts at the half sphere with `SV_ClipDistance`; the Vulkan device requires `shaderClipDistance` for it. Against a stage of its own the switch costs flat views at most 0.01 ms (`xgRenderDeviceVerify shadows`, the "either stage" rows). **A projection matrix with a negative last element and a short last column would be taken for a curved tile.**

**Soft shadows.** Only how a shadow map is read changes (`softshadow.common.hlsli`, `XGSoftShadow`); one function serves the sun's cascades and the tiles of point and spot lights. `RendererCore::ResolveSoftShadows` turns the setting and the quality tier into `RenderResources::SoftShadows` (`XGSoftOff` to `XGSoftOPCF16`), which goes into the pass constants, so changing it compiles no shaders. A light without a size takes the plain 3x3 filter, weighted by where the pixel lies in the middle texel.

1. The light's size comes with it: `LightSystemImpl` puts the tangent of half the Source Angle, or the Source Radius, into `SceneLight::Position[3]`.
2. PCSS: 8 or 16 taps on a spiral look for casters, their mean height gives the width, and as many bilinear taps filter. All compare with the plane of the surface, not one depth.
3. O-PCF asks the **block map** first: the nearest and farthest depth per block of 4 to 64 texels (`scene/ShadowBlocks.h`, `shadow.blocks.hlsl`, passes `View.Shadow.Blocks` and `LightShadows.Blocks`). Four taps of it see every texel within reach: all lit or all dark ends there. The maps are made only for an O-PCF option with a light that has a size, again only for the parts of the shadow map that were drawn, and freed after 240 frames without use.
4. Curved tiles have no use for blocks (`XGNoBlocks`) and always take PCSS.
5. A wide filter needs room: cascades get a border of `SoftSunBorder` texels and start `SoftSunReach` meters toward the sun, light tiles a border of `SoftShadowReach` + `SoftShadowMargin`. Both limit the width.

**View.Cull.** GPU culling (`CullFeature`, `scene/GpuCulling.*`) of the view's lists whose `GpuScene` is binned (section 14): its scene draws and material draws against the camera, and the scene draws against each part of the sun's cascades that is drawn (`PlanSun`, shared with `View.Shadow`). Each list and camera has a work buffer and an arguments buffer from `CullBufferStore` (key `CullKey(view, kind)` or `SunShadowKey(view, cascade, part)`, grown as needed, imported as `ShaderRead`/`Indirect`). Three compute passes each do all of the view's lists:

1. `View.Cull.Test` (`cull.test.hlsl`): per slot, the six clip planes against the instance's world bounds with a small rounding allowance, and the skipped flags (`EditorHidden`); one visible bit per slot, a 64-bit mask per block of 64.
2. `View.Cull.Count` (`cull.count.hlsl`): per page of 64 blocks, the visible slots before each block, and the page's total.
3. `View.Cull.Compact` (`cull.compact.hlsl`): the visible slots before a slot (pages, block, mask bits) give its place, so each bin's visible instances end up next to each other **in list order**, whatever order the threads run in. Also writes `DrawIndexedArguments` per bin.

It publishes `ViewCulls` (`Scene`, `Materials`) and fills the parts of the `SunPlan`; passes that draw a list declare `ReadCulled` and bind it with `BindCulled`. The arguments are read back (`View.Cull.Counts`) for the statistics, which keeps these passes alive even when nothing draws the list.

**View.Occlusion.** Occlusion culling of the scene list against the camera, planned with it (`CullFeature::PlanOcclusion`; off in the Overdraw, Wireframe, Lit Wireframe, Texture Density and Lit Edges views and with `XG_RENDER_OCCLUSION=0`) and added after the pass that drew it (`AddOcclusion`). `CullBufferStore::AcquireOcclusion` keeps two buffers per view: what was visible last frame (one uint per instance slot, everything visible when new) and the pyramid. With it on, the list of `View.Cull` only holds what is in view **and** was visible, tested by `cull.occlusion.hlsl` instead of `cull.test.hlsl`.

1. `View.Occlusion.Depth` (`cull.pyramid.hlsl`): the farthest depth per texel, level by level down to 1x1, in one GPU-written buffer (`PyramidLevels`). Level sizes round up, so each texel covers its pixels at any view size.
2. `View.Occlusion.Test` (`cull.occlusion.hlsl`, late): projects the 8 corners of the world box, widens the rectangle by a pixel, takes the level where it is at most 3 texels wide and compares the nearest depth with the farthest stored one, with an allowance for rounding. Writes what is visible for the next frame, and marks what is visible but wasn't drawn. `BehindPyramid` is the same test on the CPU, for the checks.
3. `View.Occlusion.Count`, `.Compact`: the shaders of `View.Cull` make the late list (`ViewCulls::SceneLate`) and its arguments. The hidden count travels with them and is read back (`View.Occlusion.Counts`, `RenderViewState::Occluded`).

`View.Scene.Late` or `View.GBuffer.Late` then draws the late list. The memory needs no reset on camera cuts or resizes: whatever the early list missed is found by the late test in the same frame. `DrawObjects` passes draw both lists, or cull on the CPU when they clear the depth or bring their own.

**View.Meshlets.** Drawing the scene list by meshlet, planned with occlusion culling (`CullFeature::PlanMeshlets`) for the bins in `GpuScene::MeshletBins()`: their mesh kept its meshlets (`RenderMesh::MeshletCount`, at least `RendererCore::MeshletMinCount`), their material has the meshlet pipelines, and together they have at least `MeshletMinTriangles`. A *cluster* is one meshlet of one instance; every bin has its clusters in blocks of 64. Shared code is in `meshlet.common.hlsli`. Four compute passes, early (after `View.Cull`) and late (after `View.Occlusion`):

1. `.Test` (`meshlet.test.hlsl`): per cluster, its instance's skipped flags, its sphere against the clip planes and, late, its box against the pyramid. Writes the visible triangles per cluster, the block's total, and late what is visible for the next frame.
2. `.Count` (`meshlet.count.hlsl`): per page of 64 blocks, the triangles before each block.
3. `.Plan` (`meshlet.plan.hlsl`, one thread group): decides per bin whether it is drawn by meshlet, and gives it its place in the index list. A bin gets room for all its triangles **in view**, so its late triangles always fit; a bin without room is drawn whole. Writes two `DrawIndexedArguments` per bin, by meshlet and whole, one of them empty, then `MeshletCounts`.
4. `.Indices` (`meshlet.emit.hlsl`): writes `cluster in bin * 64 + local vertex` for each corner, in cluster order. Threads write next to each other; scattered writes were 8 times slower.

`RecordBins` records both draws of such a bin. The one by meshlet uses the shader's meshlet pipelines (`RenderShader::MeshletForward/GBuffer`, or `LitMeshletPipeline`): the engine's vertex stage `surface.meshlet.hlsl` without vertex input, and the shader's own pixel stage. `MeshletDrawConstants` replaces the transform in the draw constants. Those pipelines are made on workers when a mesh with meshlets first uses the shader (`RequestMeshletPipelines`); until then it is drawn whole. `CullBufferStore::AcquireMeshlets` keeps the buffers per view; the index list grows from the triangles in view read back (`View.Meshlets.Counts`), from 32 MB up to `MeshletMaxIndexMB`. The Meshlets debug view draws forward with `MeshletViewPipeline`; Overdraw, `DrawObjects`, shadows and material lists draw whole meshes.

The model loader hands meshlets to `Renderer::CreateMeshWithMeshlets`. `PackMeshlets` checks them against the mesh and packs them into one buffer; meshlets that don't fit the mesh are dropped with a warning and the mesh is drawn whole.

**View.Shadow.** The sun's shadow (`ShadowFeature`, `scene/SunShadows.*`). Only for views lit by their world (`ViewLit`), whose world has an environment and draws, and whose `ShadowLight` is a directional light. One to four cascades (`ShadowCascades`; 0 uses the defaults) lie around the camera, each a sphere that reaches to its end (`SunCascadeEnds`: `ShadowCascadeSplits` as shares of the Shadow Distance, or of the camera's far reach when that is shorter; kept rising and 0.02 apart, balanced when the first is 0), as square tiles of one D32 texture per view that is kept between frames (`SunShadows::Acquire`, freed after 240 frames without use). Total edge = `ShadowResolution` rounded down to a power of two, 256 to 4096:

| Cascades | Tiles | Texture for 2048 | Memory |
|---|---|---|---|
| 1 | one of 2048 | 2048 x 2048 | 16 MB |
| 2 | two of 1024, side by side | 2048 x 1024 | 8 MB |
| 3 | three of 1024, a quarter unused | 2048 x 2048 | 16 MB |
| 4 | four of 1024 | 2048 x 2048 | 16 MB |

1. `PlanSun` runs once per view and frame, from `View.Cull` or here, and leaves a `SunPlan` on the view's blackboard.
2. A cascade's texels lie on a grid fixed to the sun's axes (`SunAxes`), and texel t is stored at t modulo the tile size. When the camera moves, `MoveSunCascade` returns only the strips that came into range, plus the parts `NoteSunChange` marked because a caster changed there (`GpuScene::CasterChanges`, passed on by `LightShadowFeature::SetupFrame`). `CutSunPart` cuts them where the tile wraps around.
3. Depth is measured from a start that stays put until the camera has moved half the radius along the sun. Then the cascade is drawn whole. Casters nearer to the sun are flattened onto the near side by the rasterizer (`GraphicsPipelineDesc::DepthClamp`), and each part's cull matrix (`SunCullMatrix`) reaches far toward the sun, so tall and distant casters are kept.
4. The pass clears and draws each part in its scissor with one command list. Without parts there is no pass.
5. While the sun turns, everything is drawn each frame, so the spheres are fitted to the visible part, which has fewer casters. An orthographic view uses one cascade around its whole box.

`XGShadowCascades` picks the cascade by distance from the camera and blends into the next one, or into full light after the last, over the last tenth. The offset along the normal grows with the texel size and the depth bias with the reach. Publishes `ViewShadow`.

The Shadow Cascades debug mode (`RenderViewDebugMode::ShadowCascades`, `XGDebug.x` 8) tints the brightness of the lit frame in `XGApplyEnvironment`, with the cascade and blend from `XGCascadeAt`, which the shadow uses too. `TestCascadeView` (`only=cascadeview`) checks every pixel against the expected cascade.

**View.Clear.** Imports the view's persistent colour texture as `Output` (`ShaderRead → ShaderRead`), creates the transient `View HDR Color` (RGBA16F) and `View Depth` (D32), and clears both (colour with the camera's clear colour converted to linear; transparent for views that keep their contents; black for debug modes that skip features). Publishes `ViewResources`.

**View.Lit.** Per-view draws (`SetRenderViewDraws`) through `AddViewPass`.

**View.Materials, View.Scene.** Material draws (previews) and the world's scene draws through `AddViewPass(..., lit = true)`: read the shadow maps and sampled render textures, write colour and depth with `Load`. At record time `RecordSceneDraws`:

1. `CollectDraws`: skip editor-hidden draws when asked and draws the pass's classifier refuses (outside its `DrawMode`, shaders not tagged `Forward`); frustum-cull by mesh bounds against the view-projection (`OutsideView`, one plane test per corner set); build a `DrawItem` key `MakeDrawKey(0, shader, material, mesh, depth)`; radix sort. Scratch is `thread_local`, since passes record on several threads, and the drawn/culled counters are added with `atomic_ref`.
2. `RecordBatches`: `BuildBatches` splits the sorted items into runs with the same mesh and material (keys may collide, so the draws themselves are compared). Each batch binds its pipeline and constants once (`BeginMaterial`: pass constants once per pass, the shader's forward or G-buffer pipeline, `MaterialConstants` with 16 params + 4 bindless indices through `SetConstants`; draws without a shader use the lit fallback pipeline with their first texture) and is one instanced draw (`RecordBatch`): the draw indices go into the frame's upload memory, and `DrawConstants` (128 bytes of push constants: view-projection, then `InstanceBuffer` = the list's GPU scene, `ListBuffer`/`ListOffset` = the index list) let the vertex shader find each instance's world rows (`XGLoadTransform(SV_InstanceID)`, `draw.common.hlsli`). When the GPU scene doesn't hold the list it falls back to one direct draw per item (`InstanceBuffer = DirectDraw`, world rows in the constants), which `View.Lit` always uses.
3. A list the GPU culled skips both: `RecordBins` classifies and sorts the bins with the same classifier and key (depth 0), binds each like a batch and records one `DrawIndexedIndirect`, `ListBuffer` being the work buffer and `ListOffset` the bin's first slot. Drawn and culled counts come from the newest arguments read back.
4. The overdraw and wireframe debug modes bind one pipeline for everything (`DebugPipeline`) and batch by mesh alone (bins stay per material). Texture density does too, but keeps the material in the batch, for its texture's size.

Shadow casters and `DrawObjects` use the same path through `RecordList` (selected-only object draws always on the CPU; shadow batches share the shadow pipeline and mesh; with an override material every draw of a mesh is one batch). `XG_RENDER_INSTANCING=0` makes every batch one draw (`RenderResources::MaxBatch`). Each view counts its mesh draw calls and the meshes they drew (`RenderStats::DrawCalls`/`DrawInstances`, the Frame panel's Draw calls tile).

`DrawMode`: `Forward` (all), `ForwardOnly` (in deferred views: draws without a shader or without a G-buffer stage), `GBuffer`. `AnyInMode` skips adding a pass that would draw nothing.

**View.GBuffer / View.DeferredLighting.** G-buffer: the view colour (emissive) plus albedo (RGBA8 through an sRGB target view), normal (RGBA16F) and material (RGBA8) in one MRT pass, testing and writing depth. Lighting: a fullscreen `pass.deferred.hlsl` into a new HDR colour with the inverse view-projection; that colour becomes `ViewResources::Color`. When a feature published `xg.View.AmbientOcclusion`, `PassConstants::Occlusion` holds its bindless index, and the red channel scales the ambient light (and other lights by the feature's Direct Light).

**xg.AmbientOcclusion** (`features/AmbientOcclusion.*`, gap BeforeLighting). SDAO, the author's shifted disc of 2009: points spread through the sphere that touches the surface from outside, projected once, each asking whether something is in front of it. The touching sphere is also that of "Volumetric Ambient Occlusion" (Szirmay-Kalos et al., 2010). Passes: `Occlusion` (`pass.sdao.hlsl`: light in red, the pixel's four sides in green), `Blur 1` and `Blur 2` (`pass.sdao.blur.hlsl`, 3x3 that stops at the sides) and, at half resolution, `Grow` (`pass.sdao.grow.hlsl`). The view's axes, angles and depth range come from its view-projection. Points outside the picture don't count, and a surface seen from its back counts as facing the view. Without a G-buffer the normals come from the depth: per axis, the neighbour on the side where the surface goes on in a straight line.

**View.BounceLight** (`AddBounceLight`, `pass.bounce*.hlsl`, both bases). `xg.AmbientOcclusion` with Bounce Light above 0 leaves a `ViewBounceLight` on the blackboard; the passes run after the lighting, from this frame's lit colour, so there is no history. At half resolution, 8 or 16 points (Samples) in a disc of Bounce Radius each stand for a piece of surface: its colour times `cos * cos * area / (pi * distance^2)`, at most 1, faded out towards the radius. The sum doesn't depend on the number of points. Nothing is looked for between two surfaces, and what isn't in the picture sends nothing. Then a 3x3 blur at strides 1, 2 and 4 that stays on one flat surface (`Blur 1` to `Blur 3`), and `Add` blends light times albedo over the lit colour. Fog is taken off the light that is read and put on what is added. Surface debug modes leave it out.

**View.Surfaces (xg.Forward).** The G-buffer for the bounce light, drawn by the shaders' G-buffer stage after `View.Scene` (`AddGBufferPass`, shared with `View.GBuffer`). Shaders without that stage get no bounce light and send none.

**View.Depth (xg.Forward).** Draws the depth before the view is lit, only when `ExternalFeatures::Wants(BeforeLighting)`: something runs in that gap (Ambient Occlusion with Intensity 0 doesn't count). Without it, `View.Scene`, `View.Occlusion.*` and `View.Scene.Late` run as usual after the gap. `InDepthPass` decides what it takes: shaders with a G-buffer stage and the tags `Forward` and `DepthOnly`. One pipeline draws them all (`scene.overdraw.hlsl`'s vertex stage, or the meshlet one), so batches only split by mesh. The occlusion culling then happens here (`View.Depth.Late` draws what it adds), and `View.Scene` draws both lists in one pass. World and clip positions are `precise` in `draw.common.hlsli`, so the scene's draws pass the depth test (less or equal) with the same depth. Draws it leaves out are lit with pass constants without occlusion (`PassSet::Unoccluded`). The shader build takes `DepthOnly` off a surface shader whose SPIR-V discards (`ShaderAssets.CutsPixels`, processor 14).

The Ambient Occlusion debug mode (`RenderViewDebugMode::AmbientOcclusion`, `XGDebug.x` 9) shows `XGOcclusionAt` as stored, through `XGDebugColor`. `DebugSkipsGap` lets only the features before lighting run in it.

**View.OutputTransform.** Reads `Color` (HDR) and optionally the `xg.View.Exposure` entry published by a feature; writes `Output` with `DontCare` (or `Load` plus the blend pipeline for views that keep their contents). Constants: exposure and tonemap curve resolved for the view (`ResolveView`; previews use their world's environment), debug output mode. From here `Color = Output`, so later gaps see the sRGB texture. With the histogram debug flag it also adds `View.Histogram` (quarter-size luminance, read back through `ReadbackStore`).

**xg.ColorGrading** (`features/ColorGrading.*`, `grading.common.hlsli`). Adds no pass: its Setup puts a `ViewColorGrading` on the blackboard, and the output transform gets it as `GradingConstants` (80 bytes, `XGParams[1..5]`). Exposure, then white balance (Bradford, from the black body's white point to 6,500 K) in one matrix with Rec.709 to AP1, the ACEScct curve, the CDL, saturation with Rec.709 weights, back to Rec.709 cut at 0, then the tonemap. Default settings leave the constants off, and the old path runs.

**xg.EyeAdaptation** (`features/EyeAdaptation.*`, `pass.exposure.hlsl`, gap BeforePost). Compute: `Clear`, `Measure` counts the luminance of every 4th pixel each way into 64 bins from -8 to +8 stops, `Adapt` averages them without the ignored shares and moves the value. A bin also holds the sum of where in it its pixels are, so the average isn't rounded to a bin. Bins, value and target are one buffer per view that stays from frame to frame (`EyeAdaptationStore`), 32-bit floats: with 16 bits the steps at 240 frames per second get lost. The step is `1 - exp(-time x 2.303 / seconds)`, so it doesn't depend on the frame rate; the time comes from `Renderer::SetFrameTime`, in real time like mood fades. It starts over on a view's first frame, after frames without it and at `ViewHistory::Cut`. The result is the 1x1 `xg.View.Exposure`. At Strength 0 it fades out, then adds no passes. `PublishesExposure` sorts features that create that entry first in their gap, and `PipelineAsset.InGap` shows them so. While a view has a buffer it isn't kept as an unchanged picture.

**View.AntiAliasing** (`features/AntiAliasing.cpp`). `WantsAntiAliasing` decides for a view: the setting resolved by `RendererCore::ResolveAntiAliasing`, no kept contents, a debug mode that shows the lit frame. Then the output transform writes the transient `View Jagged Color`, and the filter goes from there into `Output`; otherwise the output transform writes `Output` as before and nothing is added. The picture is read raw to find edges (sRGB values, as strong as the eye sees them) and blended as linear colour, weighted by alpha so see-through backgrounds don't darken edges (`antialiasing.common.hlsli`).

- FXAA: `pass.fxaa.hlsl`, one pass.
- SMAA 1x at its highest preset: `View.AntiAliasing.Edges` (`RG8Unorm`, cleared), `.Weights` (`RGBA8Unorm`) and the blend. The first two are the reference shader in `3rdparty/smaa` (`smaa.common.hlsli`), the blend is our own. `RendererCore::CreateSmaaTables` uploads its two lookup textures.
- The pipelines are made when a view first needs them.
- Views on TAA skip it. Views that asked for TAA and can't have it get SMAA.

**View.Velocity** (`features/Velocity.*`). How far each pixel moved since the last frame, in UV (now minus then, `RG16Float`), without the jitter. `View.Velocity` works it out from the depth and the camera of the last frame for every pixel (`pass.velocity.hlsl`); `View.Velocity.Moved` then draws the objects whose transform changed over it (`scene.velocity.hlsl`), only when there are any. `GpuScene::Moved` lists them, with the frame after an object stopped. A new object, or one in a slot that was emptied, has no motion of its own in its first frame. The passes are added only when TAA is on or a feature binds `xg.View.Velocity` (`ExternalFeatures::Reads`).

**View.TemporalAA** (`features/TemporalAntiAliasing.*`, `pass.temporal.hlsl`). `RendererCore::SetupView` decides for a view: the Game kind, not a render texture, contents not kept, a debug mode that shows the lit frame.

- The projection is shifted by one of 16 positions in the pixel (Halton 2, 3 around their mean). `ViewData::SteadyViewProjection` is the camera without the shift: overlays, world UI and measuring use it.
- The history is read with a Catmull-Rom filter where the nearest surface around the pixel was a frame ago. It is clipped to the colours around the pixel: their smallest and largest, and their mean plus or minus one standard deviation, with 0.5% room for the rounding of 16-bit colours.
- A frame's share is `1 / (frames + 1)`, at least 0.1. Colours above white count less, so one bright sample doesn't flicker, and colours are weighted by alpha.
- While the scene and camera are the same as a frame ago (`ViewFingerprint` with `sceneOnly`), 8 frames are clipped, 8 more are averaged without clipping, and then the picture is held without a shift.
- A cut, a resize or a jump of the field of view by more than 1.25 times starts over. A slow zoom doesn't.

**View.Density.** Only with `RenderViewDebugFlags::Density`, in every debug mode. Draws the view's scene list again into its own quarter-size `R32G32B32A32Float` target and depth with `scene.density.measure.hlsl`: draw slot + 1, texels per metre, depth, clip w. It is culled on the CPU, apart from the view, so it changes nothing in the picture. The result is read back and summed per draw slot: `Renderer::GetRenderViewDensity`, with one `RenderViewDensityItem` per draw. `SceneDriver::GetDrawOwners` turns slots into actors and `ResourceSystem::FindLoaded` turns textures into assets. What counts as too dense is decided in C# (`DensityAnalysis`).

**View.Grid, View.DebugLines.** Overlays on the sRGB colour, blended, without writing depth. `scene.lines.hlsl` reads `DebugLine`s from a buffer and makes each a strip of six vertices, one pixel wide with a soft edge; it cuts lines at the near plane itself. `LineNearer` brings lines two pixels nearer, so a surface they lie on hides nothing of them up to about 60 degrees to the view; at steeper angles parts of a line can be hidden. Debug lines come from the frame's upload memory; `SceneOnly` lines only in Scene views.

**UI (AfterViews).** Imports the colour of any view the surface's draw list shows that this graph didn't draw (secondary surfaces, views drawn earlier in the frame), reads every shown view colour, and writes the backbuffer with a clear. Pipelines are created lazily per surface format. The UI pass reading view colours is what keeps views alive through culling: **a view nobody shows and nobody samples is culled away**.

---

## 11. Module features (`features/ExternalFeatures.*`, `xgRenderPass.h`)

### 11.1 Registry

**Types** (`RegisterType(owner, XG_RenderFeatureTypeDesc*)`): a stable id, display name, icon, default gap, allowed gaps, view kinds, flags, up to 16 slots, up to 32 settings in a block of at most 256 bytes with defaults, and Setup/Create/Destroy callbacks. Type handles have bit 63 set (`TypeHandleBit`) so they can't be confused with instance ids. Descs are size-versioned: the registry checks `Size` against offsets (`TypeDescWithoutSettings`, `TypeDescWithoutIcon`, ...) so older callers keep working.

**Instances** (`Add(owner, type, XG_RenderFeatureDesc*)`): gap (or the type's default), view kinds narrowed to the type's, order, optional name, slot bindings, user pointer (or one from `Create`), initial settings. The key is `"<type id>"` or `"<type id>/<name>"`. `_features` is kept **sorted by (the gap's `XG_RenderGapRunOrder`, order, sequence)** with `upper_bound`, so run order is stable and equal orders keep insertion order. `GetFeatures` lists in that order; it's also the order stage cuts index.

**Bindings** (`ParseBinding`): `xg.View.Color`, `xg.View.Depth`, `xg.View.Exposure`, `xg.View.AmbientOcclusion`, `xg.View.Velocity` (read only, not in `BeforeLighting`), an entry name, or `new:<entry>` (a write slot creating the entry).

**Ownership.** The renderer never calls into a module that's gone: `UnregisterOwner(owner)` drops the module's types (with all their instances) and its instances without calling it; instances it added of other modules' types are freed through those types' `Destroy`. The destructor only frees instances of built-in types.

### 11.2 Gap features

`AddGapFeature` adds a `GapFeature` per gap into the base pipeline; its `SetupView` calls `ExternalFeatures::Run(gap, setup, resources)`.

### 11.3 Run (per view, per gap)

```
skip if no instances, no view targets, or the debug mode skips features
cut = StageCutIndex(all instances, view.StageFeature, view.StageMode)   (log once if missing)
ids = instances with gap == this gap, enabled, not failed, kind accepted, StageCutRuns(i, cut)
for each id:
    re-find (a callback may have removed things)
    skip module types when XG_RENDER_FEATURES=0
    every required read slot must resolve to an entry, else Fail("setup")
    checkpoint = graph.Save(); saved ViewResources; saved ExternalSlots
    context: feature, type, setup, resources, view, targets, slots
    world-0 views: ViewSettings = settings blended by Mood Zones at the camera eye
    result = type.Setup(user, &_setupApi, context)
    instance gone -> Restore, continue
    post-checks: every pass writes something and has an execute;
                 the view colour/depth weren't advanced without Set
    failure -> Restore(checkpoint), restore targets and slots, Fail(...)
    success -> wrap each pass's execute (below)
```

Every setup-table call validates its arguments against the instance's slots and the graph (`CheckLatest`: the ref is the latest version; `FormatMatches`: the slot's format class; `SlotAt`; at most 64 passes per setup; size and format resolution in `ResolveTexture`). A misuse writes `context->Error` and makes the call return 0; the setup is then treated as failed regardless of what it returns.

`Fail` sets `Failed` and logs once: `[Render] render feature "<key>" of module N failed in setup|execute: <reason>; it is disabled`.

### 11.4 Execute wrapping

For passes with a module execute callback, `SetMainThread()` is set and the lambda:
- re-finds the instance and returns if it was removed, disabled or failed in the meantime;
- builds an `XG_RenderCommandContext` (pass context, reads with their linear flags, storage writes, HDR flag, compute flag);
- calls the module; a non-zero status or a context error disables the instance (`Fail("execute")`). The pass's commands so far stay recorded; it's disabled from the next frame.

The command table checks too: `BindShader` must name a pass shader of the right kind (fullscreen in raster passes, compute in compute passes) with a pipeline for the target class; `Draw` and `Dispatch` require a bound shader and stay within limits (3 × 65536 vertices, 65535 groups); `TextureIndex`/`StorageIndex` only answer for textures the pass declared.

`LinearInputBit` (bit 31) is OR'd into the bindless index of float textures so `XGSampleInput` skips the sRGB decode.

### 11.5 Built-in passes

A pass without a module execute is one of the built-ins, executed by the renderer:

| Built-in | Setup call | Pipeline |
|---|---|---|
| Copy | `Copy(name, src, dst)` | `CopyPipeline` / `CopyPipelineHdr` |
| Downsample | `Downsample(name, src)` | 13-tap, half size (`CreateLike`) |
| Blur | `Blur(name, src, radius)` | horizontal + vertical passes |
| Upsample | `Upsample(name, src, base, weight)` | 3×3 tent, base size |
| Objects | `DrawObjects(name, desc, &depth)` | records scene draws filtered by tags, optional override material, `Selected`/`Clear` flags |

Filter pipelines come in pairs (`[0]` LDR target, `[1]` HDR target), chosen by the written texture's format. `DrawObjects` passes record the view's draws like `View.Scene` (and read the shadow map and sampled render textures).

### 11.6 History

`GetHistory(desc, &current, &previous)`: the key is FNV of instance id, view id and `desc->Name`. The pair comes from `HistoryStore` (section 12.1) and is imported into the graph: `current` with its real start state and a final state of `ShaderRead`, `previous` read-only. Writing `current` makes the pass non-cullable, since it's an import write.

### 11.7 Settings and Mood Zones

Each instance owns its settings block; `SetSettings(id, offset, data, size)` clamps every setting it touches to the type's range (asset GUID settings aren't clamped). `GetSettings` inside setup returns `ViewSettings` when Mood Zones changed anything for this view, else the instance's block.

`MoodZones` (pure math, tested headless): `MoodZoneInfluence` is 1 inside the shape (box or sphere), falling linearly to 0 over `BlendDistance`. `SortMoodZones` orders by layer, then priority, stable. `BlendMoodSettings` applies the overrides for this type group by group. A group is the zones of one priority: per setting, the weighted average of the zones that set it (weight `Weight × influence`) goes over what is below by `1 - Π(1 - w)`. Ints round; bools and `XG_RenderSettingSwitch` settings take the heaviest zone's value once that combined weight reaches half (a tie: the first; `RenderSceneSystem` submits zones sorted by mood GUID, so reloading gives the same result); asset settings are never blended. In the scene layer each entry is a whole look: a value its mood doesn't set goes back, by its weight, to what is under the layer. Script moods apply one after the other. Global zones have influence 1 everywhere. Layers (`MoodLayer`): project, scene, zone, script. Only settings flagged `InMood` blend. The environment and the output transform are registered as sections (feature types that can't be added) and resolved per view the same way (`ResolveView`). `GetRenderMoodAt` names the mood on top of a setting at a position. `RenderSceneSystem` keeps the loaded scenes' settings per module (`SetSceneRenderSettings`, `AddSceneRenderSettings`); `xgCore/MoodStack.h` (tested headless) picks the one in use, runs the fades between scenes as a chain of looks (an interrupted fade goes on from the current mix) and holds the pushed moods. `RenderSceneSystem` updates it with the unscaled frame time; a fade to a mood that is still loading waits for it. Only world-0 views (the scene) blend; previews use the instance's own values.

### 11.8 Stage cuts (`features/StageCut.h`)

`SetRenderViewStage(view, feature, mode)` stores a cut on the view. `StageCutIndex` finds the feature's index in run order; `StageCutRuns(i, cut, count, mode)`: `Before` → `i < cut`, `After` → `i <= cut`, `Solo` → `i == cut`, `Without` → `i != cut`. A missing feature shows the full frame (logged once). Base features always run, so the view still ends in a displayable image.

---

## 12. Stores

### 12.1 HistoryStore (`graph/HistoryStore.*`)

One entry per key: two textures, `Current` index, `HasPrevious`, `LastUsed`, description, and `Created[2]`.

- `Acquire(key, desc, pair)`: a description change destroys and recreates both (no previous). An entry not used last frame loses its previous (`LastUsed + 1 < frame`). Returns `Current`, `Previous`, `PreviousValid`, and `CurrentState` (`Undefined` if just created, else `ShaderRead`).
- `EndFrame`: entries used this frame flip `Current` and get `HasPrevious = true`; entries unused for `KeepFrames` are destroyed.
- Both textures stay in `ShaderRead` between frames (the graph's final state).

### 12.2 ReadbackStore (`graph/ReadbackStore.*`)

GPU → CPU copies that never wait.

- `Request(graph, key, texture, format, texW, texH, x, y, w, h, name)`: clips the region; picks the slot `FrameIndex % FramesInFlight` of the key's entry (unpacking it first if it still held a pending result); grows its readback buffer if needed; imports the buffer (`Undefined → HostRead`) and adds a `Copy` pass (`CopySrc` read, `CopyDst` write, `CopyTextureRegionToBuffer` with a 256-aligned pitch). Writing an imported buffer makes the pass live.
- `RequestBuffer(graph, key, buffer, offset, size, name)`: the same for a range of a graph buffer (created with `CopySrc`). The result is its bytes: format `Unknown`, width = the byte count, height 1.
- `Harvest()` after `Device::EndFrame`: slots whose frame is at least `FramesInFlight` old are unpacked oldest first into `Latest` (tightly packed rows; an older result never overwrites a newer one). Keys unused for 240 frames are freed.
- Results arrive `FramesInFlight` frames after the request. Users: the histogram, Density Analysis, the resource viewer's probe and min/max stats.

`ReadRenderView` (thumbnails, captures) is the one blocking path: it builds a tiny graph in `_readbackGraph` (import the view colour, import a readback buffer, one copy pass), executes it into the upload list and `Flush`es, then copies the mapped data.

---

## 13. Pipelines: variants, async compile, cache

**Counting.** Every pipeline the renderer creates goes through `CreatePipeline(source, desc)` (or the job install path) and `PipelineVariants::Add(source)`; releases call `Remove`. Sources: `BuiltIn`, `Surface`, `SurfaceGBuffer`, `SurfaceShadow`, `Pass`, `Compute`. With a budget, `TakeCrossing()` reports once each time the total goes over it; `Render()` logs the breakdown as a warning. The budget comes from `Rendering.json` `pipelineBudget` via `SetPipelineBudget`.

**Async material pipelines.** `CreateSurfaceShader` (when not synchronous) copies the bytecode into a `PipelineJob` and schedules `RunPipelineJob` on a worker; the shader slot is `Pending` with a `Ticket`. Meanwhile its draws use the lit fallback. `CompileSurface` creates the forward pipeline, then the shadow caster and the G-buffer variant if the shader has those stages. `CollectPipelines` (start of every frame) installs finished jobs: a job whose shader slot died or got a new ticket is discarded and its pipelines destroyed; failures log and fall back. `WaitPreviewPipelines` blocks when a Preview view (material editor, thumbnails) draws a pending material, so previews never show the fallback. `WaitPipelines` (shutdown) waits for all.

**Cache file.** `~/ExtremeFocusGames/XGE/Cache/Pipelines/<PipelineCacheName>.xpc` (folder from `XG_RendererSetCacheFolder`). Layout: an 88-byte `PipelineCacheHeader` (`"XGPC"`, version 1, 64-byte name, blob size, FNV-1a hash of the blob) followed by the device blob. `UnpackPipelineCache` rejects another name or version, a truncated file or a hash mismatch. Saving happens when the miss count changed and no compile happened for 300 frames, and at shutdown; it writes `<file>.tmp` and renames it over the old file. `XG_RENDER_PIPELINE_CACHE=0` turns it off.

---

## 14. Scene data

**DrawSource** (`graph/DrawSource.*`). `MakeDrawKey(layer, pipeline, material, mesh, depth)` packs layer (4 bits) | pipeline slot (16) | material slot (16) | mesh slot (16) | depth (12, clamped 0..1) from the most significant bit down. `BuildBatches(items, maxCount, same, batches)` splits sorted items into runs for which `same(first, item)` holds. `SortDrawItems` is a stable LSD radix sort, 8 bits per pass, **skipping byte positions that are equal in every key** (computed as `AND` vs `OR` of all keys), which usually leaves 3–5 passes.

**GpuScene** (`scene/GpuScene.*`). Every render world (`RenderWorld::Instances`) and every view's material draws (`RenderViewState::Instances`) own one, updated by `RendererCore::UpdateInstances` before the frame records anything. `Update(resources, draws, changed)` turns the draws in the `changed` slots, and those that moved last frame, into 144-byte `GpuInstance`s (world rows with translation in `.w`, previous world rows taken from the same slot last frame, world-space AABB from the mesh bounds, mesh, material, flags) and compares them with a CPU mirror. Every draw is visited instead when the whole list was replaced (`DrawChanges::All`), a mesh was created or destroyed (`RenderResources::MeshVersion`, since bounds come from the mesh) or the last upload failed. An empty draw (mesh 0) keeps its place; `Instances()` counts all slots, `Live()` those that hold a draw. Only changed contiguous runs are copied (through transient upload memory into a device buffer that doubles from 256 instances); growth re-uploads everything. A static frame uploads nothing. The copies are fenced by `ShaderRead -> CopyDst -> ShaderRead` barriers in the upload list; between frames the buffer stays `ShaderRead`. Instanced draws read it through its raw buffer index (`BufferIndex()`); it's also the input of GPU culling. `RenderStats::Instances`/`InstanceUploads` (the scene's world).

**Bins.** Lists of at least `CullThreshold` draws also get bins (`InstanceBins`), one per mesh and material. `GpuInstance::Bin` holds the id, which stays the same while the bin has instances, so a new mesh doesn't change the other instances. Bins are updated per changed instance (`Add`, `Remove`, `ChangeFlags`); `Regroup` lists the slots again only when one joined or left a bin. Empty draws are in no bin. Two small buffers go up when they change: the slots (instance indices grouped by bin, in list order) and the bins (`GpuBin`: first slot, count, index count). `Binned()` is false when the list is short or an upload failed, and the CPU path takes over. `InstanceNoBounds` in the flags marks meshes without bounds, which are never culled.

---

## 15. Engine side

**SceneDrawList** (`xgCore/SceneDrawList.h`, owned by `SceneDriverImpl`). Every draw of the scene owns a slot for as long as it exists: the archetype drive system and the mesh render system keep the slots of each element in its `SlotState`, and the n-th `Graphics.DrawMesh` of a frame uses the n-th of its own slots. A freed slot gets an empty `SceneDraw` until it's reused. `Submit` sends the changed slots with `Renderer::UpdateSceneDraws(slots, draws, count, total)`; `RendererCore` ignores those that are equal to what it has, and gives the list a new `DrawChanges::Version` otherwise (`ViewFingerprint` hashes that instead of the draws). `SetSceneDraws` still replaces the whole list.

An element is looked at again when something it depends on may have changed:

| Change | Reported by |
|---|---|
| Its data, or it was added or turned on or off | `ComponentDataRegistry::TakeTouched`: the pool flags every element handed out for writing (`Get`, `GetDense`, `GetDenseActive`, a script's `ref DataN`), because writes through a pointer can't be seen. Systems that only read use `PeekDense` |
| Its world matrix | `TransformSystemImpl::AddWorldQueue`: actors are queued wherever a world matrix is written. A driver's exposed actors lead back to the driver |
| Hidden or selected in the editor, material override | `MeshRenderSystemImpl::EditorFlagChanges` |
| Any resource loaded, failed, went stale, or a type (un)registered | `ResourceSystem::GetChangeVersion`: every element is looked at once |
| Another renderer | Every element, into an empty list |

A new input to these draws needs a signal here, or the change shows up only when something else touches the element. `TransformSystemImpl::Update` works from a list of dirty actors as well, so a still scene doesn't walk the hierarchy.

**RenderSceneSystemImpl** collects cameras (`Main` = the flagged camera with the highest priority that doesn't target a render texture), render texture bindings, the sun's shadow settings (`LightSystemImpl::GetSun`) and mood zones, and hands them over each frame (section 2).

**RenderPipelines** (`xgCore/RenderPipelines.*`) applies `.xrp` pipeline data (`.xdl`, an Async `pipeline` resource) to the renderer's registry:
- Scene and Game views run their assigned pipeline, else the default; Preview and Thumbnail run the default; an unassigned default is `engine/assets/pipelines/forward.xrp`.
- Each enabled feature that runs at the current tier becomes an engine-owned instance. A **structural** change (types, gaps, order, views, names, bindings, which settings are set, a type appearing or disappearing) rebuilds the instances; a **value** change only rewrites settings.
- `ApplyCode`: instances that other modules add from code get the settings stored for their key in the pipeline (Game over Scene over default), over the values their code gave them; removing a stored value restores the code's. A stored Enabled state holds the instance on or off while stored; the code's own latest state comes back when it's removed.
- The editor's unsaved draft runs in place of the data; a dropped draft keeps running until the data is current, so saving doesn't flash the old state.

**NoCodeFeatures** registers `xg.FullscreenPass` and `xg.DrawObjects` as `XG_RenderBuiltinOwner` types on the same C ABI. Their asset settings (shader, material GUIDs) resolve through the resource system, acquired on first use and released after 300 frames without a request.

---

## 16. Introspection

### 16.1 Frame snapshot

`GetFrameSnapshot` marks the frame it was asked in (`_snapshotAsked`). While asked within 120 frames, `BuildAndExecute` calls `CaptureFrame(graph)` after the main window's execute. The capture goes into a ring of `FramesInFlight + 2` slots keyed by the device frame index, recording per pass (in `Order`) the name, feature, group, owner, flags, barrier count and accesses, and per resource the name, size, format, imported/placed/buffer flags, bytes (`TextureBytes`) and first/last pass. `ResolveTimestamps` runs after `Device::EndFrame`: when the device reports ticks for frame *F*, the capture for *F* gets per-pass GPU times from consecutive timestamp slots and becomes the snapshot. Without timestamps, the previous frame's capture is published untimed.

`RenderStats::GpuMs` is the span between the main window's first and last slot, from a separate ring (`_mainTimestamps`).

### 16.2 Resource viewer

`SetFrameInspect(desc)` names a resource by its index in snapshot order plus its name (to catch a changed graph). `AddInspectPasses`, on the compiled main graph:
- finds the resource by walking `Order` the same way the snapshot does; a name mismatch → `NotFound`; buffers, surfaces and empty sizes → `Unsupported`;
- creates or resizes a persistent viewer texture (max 8192², registered as a UI texture slot);
- `Save()`, imports it, adds a "Frame Inspect" pass (`pass.inspect.hlsl`, range and channel mask in push constants), optionally readback requests for a probe texel and full-texture min/max stats;
- `Compile()` again; on failure `Restore` and recompile without it.

The viewer is released 120 frames after the last ask.

### 16.3 Stats and logs

`UpdateLastStats` fills `RenderStats` (224 bytes): views, render targets rendered/skipped and their bytes, passes, render passes, barriers, pooled textures, draws, culled, lights, instances, uploads, debug lines, CPU/wait/GPU ms, culled passes, transient textures and bytes, placed and heap bytes, compile cache counters, pipeline counts by source and budget, compiling jobs, pipeline cache hits/misses, compile ms, recording chunks/threads/encoded passes/record ms, mesh draw calls and the meshes they drew, draw lists culled on the GPU and the instances they tested, draws hidden behind others.

Logs: the init line; `[RenderGraph] transient heaps ...` when heap bytes change; with `XG_RENDER_STATS=1`, `[Render] <name> frame N: ...` every 120 frames and the compile cache line; with `XG_RENDER_GRAPH_DUMP=1`, every recompile with its reason and dump, cache reuses, and view history resets.

---

## 17. Threading summary

| Work | Thread |
|---|---|
| Graph declaration (all feature setups, module setup callbacks) | render thread |
| Compile | render thread |
| `Prepare`, `PlanChunks`, `Encode` (main-thread passes) | render thread |
| Recording chunks | render thread + job workers |
| Built-in pass executes | any recording thread: read shared state, record only |
| Module pass executes | render thread (encoded), replayed on any thread |
| Material pipeline creation | job workers |
| Installing pipelines, `EndFrame`s, harvest | render thread |

Rules that keep it safe: executes only read state that doesn't change during `Execute`; scratch is `thread_local`; counters use atomics; handle tables never move entries; `AllocateTransient` locks; transient upload arenas retire at `EndFrame`.

---

## 18. Invariants and gotchas

- **Declaration order is execution order.** Cull removes passes; nothing reorders them.
- **Every write returns a new ref; store it.** Writing an old version is a validation error. Features share the latest versions through `ViewResources` and `ExternalSlots`.
- **Culling is by consumption.** A pass whose output nobody reads disappears with its execute. Use `SideEffect()` for passes that must run (or write an import).
- **The hash ignores lambdas.** A change in what an execute does never invalidates the plan; a change in uses (even a load op) does.
- **`Load` on a fresh transient is an error.** Clear it or use `DontCare` on the first write.
- **Merging needs `Load` on every attachment and the same group.** A pass that clears or changes group starts a new render pass.
- **Chunks never split a merged render pass.** A long merged run lowers parallelism.
- **Store ops come from the last merged pass, load ops from the first.**
- **Aliasing lifetimes extend to the end of the merged render pass.**
- **Placed texture state is tracked per placement**, so the first use in a frame aliases from whatever the memory held last.
- **Module executes are main-thread.** Their commands are encoded, so an arena failure inside `SetConstants` isn't seen at replay.
- **The graph accepts colour slots up to 7, the executor binds up to `MaxColorTargets` (4).**
- **Readback results lag by `FramesInFlight` frames.** So do the drawn and culled counts of lists the GPU culled.
- **Secondary surfaces render inside `SubmitUISurface`**, before the main window's `Render()`, sharing the frame context.

---

## 19. Environment variables

| Variable | Effect |
|---|---|
| `XG_RENDER_STATS=1` | periodic frame stats, compile cache and pipeline logs |
| `XG_RENDER_GRAPH_DUMP=1` | recompiles with reason and pass list, cache reuse, history resets |
| `XG_RENDER_NO_ALIAS=1` | pool instead of placed transients |
| `XG_RENDER_NO_GPU=1` | software adapters only (`rhi::AdapterChoice`) |
| `XG_RENDER_PARALLEL=0` | single-list recording |
| `XG_RENDER_INSTANCING=0` | one draw per mesh (no batches) |
| `XG_RENDER_GPU_CULLING=0` | cull every list on the CPU |
| `XG_RENDER_GPU_CULLING_MIN=<n>` | the draws a list needs to be culled on the GPU (256) |
| `XG_RENDER_OCCLUSION=0` | no occlusion culling, and no meshlets |
| `XG_RENDER_MESHLETS=0` | every mesh drawn whole |
| `XG_RENDER_MESHLETS_MIN=<n>` | the meshlets a mesh needs to keep them (96) |
| `XG_RENDER_MESHLET_TRIANGLES=<n>` | the triangles of such meshes a view needs to draw by meshlet (3,000,000) |
| `XG_RENDER_MESHLET_MB=<n>` | the most memory of a view's index list (256) |
| `XG_RENDER_LIGHT_SHADOWS=<size>` | size of the light shadow atlas, 1024 to 8192, rounded down to a power of two; 0 for none. The project's setting is then ignored |
| `XG_RENDER_LIGHT_SHADOWS_KEEP=0` | draw every light shadow tile each frame, in the same places: the reference for `TestHeldShadows` |
| `XG_RENDER_SOFT_SHADOWS=<n>` | the `xg::SoftShadows` value to use; the project's setting is then ignored |
| `XG_RENDER_ANTI_ALIASING=<n>` | the `xg::AntiAliasing` value to use; the project's setting is then ignored. `xgRenderDeviceVerify` sets 1 (off) for its picture checks |
| `XG_RENDER_SUN_SHADOWS_KEEP=0` | draw every cascade of the sun whole each frame: the reference for `TestSunShadows` |
| `XG_RENDER_LIST_ORDER=1` | CPU-culled draws keep their list order, to compare with the GPU |
| `XG_RENDER_PARALLEL_CHUNKS=<n>` | force n chunks (even without workers) |
| `XG_RENDER_PIPELINE_CACHE=0` | don't load or save the `.xpc` file |
| `XG_RENDER_SYNC_PIPELINES=1` | compile material pipelines on the render thread |
| `XG_RENDER_PIPELINE_BUDGET=<n>` | starting budget (a project's setting replaces it) |
| `XG_RENDER_FEATURES=0` | module features off (built-in types still run) |

---

## 20. Verify suite

`tools/verify/xgRenderGraphVerify` runs the graph headless against a recording fake device (`bin/Debug/xgRenderGraphVerify.exe`). Tests, by area:

| Area | Tests |
|---|---|
| Graph | `TestErrors`, `TestCulling`, `TestBuffersAndCopies`, `TestStorageBuffers`, `TestComputePasses`, `TestHashAndReuse`, `TestCompileCache`, `TestCheckpoint`, `TestEditorSchedule` (an editor-like frame built and compiled) |
| Executor | `TestExecutor`, `TestTransientReuse`, `TestAliasingPlan`, `TestAliasedExecutor`, `TestCommandStream`, `TestParallelRecording`, `TestFrameTiming` |
| Model | `TestPipeline`, `TestBlackboard`, `TestStageCut` |
| Stores | `TestHistoryStore`, `TestReadbackStore`, `TestPipelineVariants` |
| Scene | `TestDrawSort`, `TestInstanceBatches`, `TestGpuScene`, `TestInstanceBins`, `TestChangedInstances`, `TestCullPlanes`, `TestDepthPyramid`, `TestCullBuffers`, `TestPackMeshlets`, `TestShadowTiles`, `TestSunCascades`, `TestMoodZones` |
| Support | `TestHandles`, `TestPointers` (xgBase handle types and smart pointers) |

`TestParallelRecording` compares the joined command logs of a one-list and a chunked execute with handles renumbered, since each executor allocates its own transients.

`TestHeldShadows` (`only=held0` to `held2`) draws a scene whose lights, draws, meshes, materials and cameras change, once keeping shadow tiles and once drawing them all. Every frame has to be the same, and still frames may draw no caster. A third time the atlas is switched off, on and to other sizes while running (`Renderer::SetLightShadowAtlas`), and the frames with the full size have to be the same again. `XG_RENDER_STATS=1` logs how many tiles are in use and were drawn. `TestLightShadows` in `tools/verify/xgRenderDeviceVerify` (`only=lights0` to `lights18`) compares point and spot light shadows with rays traced on the CPU, for every second pixel that isn't next to a shadow edge or on an object's outline, and counts how many of them lie in each cube tile and next to a seam. Runs 14 to 18 have Dual Paraboloid lights and boxes split 8 times a side: with 4 splits a few pixels at shadow edges are wrong, with none 3%. It prints a hash of each picture without shadows, to compare with other builds. `TestSunShadows` (`only=sun0` to `sun5`) does both for the sun with one to four cascades: a moving camera, casters and sun, kept against drawn whole (an edge exactly on a texel's middle may round differently, at most 4 pixels in a frame), and five frames against rays. `TestSoftShadows` (`only=soft0` to `soft3`: sun, spot, point, Dual Paraboloid) compares every option with rays traced to lights with a size. `only=keptsoft0` and `keptsoft1` are `TestHeldShadows` and `TestSunShadows` with such lights.

`TestTemporal` and `TestMotion` (`TemporalTest.inl`, `only=motion0` to `motion5` and `only=taa0` to `taa2`) check the motion against the motion worked out on the CPU, within 0.1 pixel, and TAA: when a still view settles, its error and flicker against SMAA, trails behind a moving ball, see-through backgrounds, cuts and the views that get SMAA instead.

`tools/verify/xgRenderDeviceVerify` runs the DX12 and Vulkan devices without the engine (`bin/Debug/xgRenderDeviceVerify.exe [dx12|vulkan] [software|bench|meshlets|sun]`; needs a GPU, or Windows' software renderer for DX12). Compute shaders write a list and draw arguments, an indirect draw uses both, and the picture, the arguments and the list are read back: in one command list, in three submitted together, and through the graph. `TestCulling` runs the culling shaders over random scenes of 1 to 100,000 draws and compares every list and argument with the CPU's; `TestOcclusion` does the same for the pyramid, the remembered visibility and the late lists. `TestPictures` (graphics cards only) runs the whole `RendererCore` over a town of 6,000 boxes with a turning and jumping camera, forward, deferred and orthographic, and compares every frame with and without occlusion culling. `TestMeshletPictures` adds 220 detailed meshes and compares drawing them by meshlet and whole, also with an index list that is too small. `only=device|pictures|meshlets[0-5]` runs a part. `bench` measures the GPU time with and without occlusion culling and meshlets, `meshlets` that of the prototype that compared ways to cull them, `sun` that of ways to split and keep the sun's shadow. Debug builds turn on the D3D12 debug layer with GPU-based validation, and any warning fails the run. It can't prove that every barrier is there: a GPU that happens to run the passes in order gives the right picture without them. `TestStorageBuffers` checks that the graph asks for them.
