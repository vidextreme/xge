# XGE: Building a Pipeline Editor

### Rendering workflows, from code to visual tools

**Cross-Game Engine (XGE)**  
Development progress · Work in progress

<!-- Visual: Pipeline Editor screenshot -->

---

# 1. Why a Pipeline Editor?

Rendering pipelines are easier to experiment with when their structure and settings are visible.

The goal: **bring rendering configuration into the editor**, while keeping the flexibility to define and manage features in code.

- Inspect rendering stages
- Adjust effects without changing source code
- Preview results in the same workspace

<!-- Visual: Feature list and preview -->

---

# 2. Organize the Rendering Flow

The Pipeline Editor exposes rendering features at distinct points in the frame:

- **Before Lighting**
- **After Opaque**
- **Before Post**
- **After Post**
- **Overlay**

Features declare default and allowed stages. The editor provides controls for ordering, enabling, and configuring them.

<!-- Visual: Features panel highlighting stages -->

---

# 3. Define Features in C#

A rendering feature declares its identity, placement, and resource bindings through attributes.

```csharp
[RenderFeature("sample.Vignette",
    DisplayName = "Vignette",
    Default = RenderGap.AfterPost,
    Allowed = RenderGaps.BeforePost | RenderGaps.AfterPost)]
public sealed class Vignette : RenderFeature<VignetteSettings>
{
    [Slot(RenderSlotAccess.ReadWrite,
          Format = RenderFormatClass.Color)]
    public RenderSlot Target { get; private set; }
}
```

**Metadata describes the feature; `Setup()` declares its render passes.**

<!-- Visual: Code highlight beside editor feature entry -->

---

# 4. Settings Become Editor Controls

Feature settings are ordinary C# struct fields, with optional metadata for ranges.

```csharp
public struct VignetteSettings
{
    [Setting(Min = 0f, Max = 1f)]
    public float Intensity;

    [Setting(Min = 0.01f, Max = 1f)]
    public float Smoothness;

    public Vector2 Center;
    public Color Color;
}
```

The renderer maintains per-instance settings, while the editor exposes controls to adjust them.

<!-- Visual: Inspector settings -->

---

# 5. Manage Features from Code

The same features can be registered and controlled programmatically.

```csharp
var options = new RenderFeatureOptions
{
    Views = RenderViewKinds.Scene | RenderViewKinds.Game
};

var vignette = new Vignette
{
    Settings = new VignetteSettings { Intensity = 0.35f }
};

RenderFeatures.Add(vignette, options);
```

- Target Scene and Game views
- Update settings while running
- Remove instances during shutdown or script unload

**Visual editing and code-driven control are complementary.**

---

# 6. Build Passes, Not Just Effects

Underneath the editor, a feature's `Setup()` method builds passes against a render graph.

The API supports:

- Resource slots with read/write access
- Transient textures and versioned outputs
- Raster and compute passes
- Copy, downsample, blur, and upsample operations
- Per-view settings, including values blended by Mood Zones

This connects the editor-facing workflow to the underlying rendering architecture.

<!-- Visual: Frame Graph or render-stage preview -->

---

# 7. Inspect the Frame Graph

**From pipeline configuration to execution analysis.**

XGE also includes a Frame Graph debugger to inspect the work behind the rendered result.

- Visualize render passes and dependencies
- Inspect per-pass GPU timings and execution details
- Track texture reads, writes, and transient resource lifetimes
- Monitor transient memory usage and frame statistics
- Navigate from a selected pass back to the Pipeline Editor

**Configure the pipeline. Inspect its execution. Understand its cost.**

<!-- Visual: Frame Graph screenshot, with a pass selected and the transient resource timeline visible -->

---

# 8. What's Next for XGE?

The Pipeline Editor and Frame Graph are steps toward making XGE's rendering system **flexible to extend and practical to work with**.

The current work brings together:

**C# feature definitions + runtime feature management + visual pipeline configuration + frame graph inspection**

Still a work in progress, but it's rewarding to see the engine and its tools evolve together.

**XGE · Cross-Game Engine**

<!-- Visual: Distinct editor view or closing XGE visual -->
