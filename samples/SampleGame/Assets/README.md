# SampleGame

A tour of the engine's features. Open [Scenes/Showcase](Scenes/Showcase.xcs), press **Play**, and select the actors named below. Links in this document select the asset they name.

## Scene groups (Hierarchy)

- **Parenting**: Sun > Planet > Moon. Child actors move with their parent. Props is a group nested in a group.
- **Archetypes**: Tower Ring is five actors driven by [Archetypes/Tower](Archetypes/Tower.xco), spun by their parent (`RingSpinner`). Blocky is a character archetype ([Characters/Blocky](Characters/Blocky/Blocky.xco)) that also has a `Bobber`.
- **Mesh Renderers**: built-in meshes with the default material, [Red](Materials/Red.xcm), [Blue](Materials/Blue.xcm) and [Tinted](Materials/Tinted.xcm). Tinted uses the project's own shader, [surface.tinted.hlsl](Shaders/surface.tinted.hlsl).
- **Scripts**: Spinning Cube (`OnUpdate`) and Bobbers (`OnDataUpdate`).
- **Render Textures**: Mirror Camera draws into [Mirror.xrt](RenderTextures/Mirror.xrt) (its Target is Render texture), and Mirror shows it through [Mirror.xcm](Materials/Mirror.xcm), whose shader ([surface.mirror.hlsl](Shaders/surface.mirror.hlsl)) flips it like a mirror.
  - The camera renders only while something reads the texture: clear the Mirror's Model and nothing does, so the camera is skipped.
  - Select Mirror.xrt to change its size or update mode and to see a live preview.
- **Volumes**: Global Look applies [Warm.xpp](Profiles/Warm.xpp) everywhere; Noir Zone is a box around the Mirror Camera with [Noir.xpp](Profiles/Noir.xpp) at a higher priority, so the mirror shows the room in black and white with a stronger, softer bloom.
  - A profile overrides render feature settings by name; select one to edit it.
  - Volumes blend per camera.
- **Main Camera**: the Game panel and Standalone play render through it.

## Audio

Open [Scenes/AudioRooms](Scenes/AudioRooms.xcs) and press **Play** with the sound on. Walker walks from a concrete hall into a small closet and back, and carries the Audio Listener.

- **Reverb Zones**: Hall Reverb has a long echo and Closet Reverb a very short one. Listen to the footsteps change at the door.
- **Audio Portal**: Doorway marks the opening. Door (`SoundDoor`) slides aside when Walker is near, and Radio behind it goes from muffled to clear. Select Radio during play to see its rays.
- **Walls**: Generator hums outside. The hall's red wall is [Wood](Physics/Wood.xpm), the others are [Stone](Physics/Stone.xpm) (Concrete), so it is heard best next to the red one.
- **Audio events**: SampleRadio and SampleGenerator are clips. SampleSteps picks one of three clips with a random pitch (Tools > Audio > Audio Events).
- **Mixer**: Radio plays on Music, the rest on Effects. Watch them in the Audio panel, or the total in the status bar.

## Choreo Graph

Open [Scenes/ChoreoGraph](Scenes/ChoreoGraph.xcs), double-click [GateShow](Choreo/GateShow.xcg) and press **Play**: two lanterns rise, the gate opens and Performer walks through while a lantern sinks again.

- **Performer** has the Choreo Driver: it fills the graph's slots with actors, and sets Gate Time to 1.5 instead of the graph's 1.
- **Finale** is a subpage: double-click it. Its Pick asks whether the gate is open.
- **Walk Through** shows its Halfway signal, which starts Lower the Lantern.
- Press **Preview** in the panel to try it without Play. Move By really runs there, Open Gate is acted out.

## Render features

These show in the Scene and Game panels; there is no actor to select.

1. A bloom before the output transform.
2. A light colour adjustment.
3. A soft vignette.

All three are added by [PostEffects.cs](Scripts/PostEffects.cs) when the scripts load.

[Pipelines/Showcase](Pipelines/Showcase.xrp) is the project's pipeline (**Project Settings > Rendering**): double-click it for the Pipeline Editor.
- The three effects from PostEffects.cs show there as "Added by Code". Select one to change its settings, which the pipeline stores and applies each time the scripts add the instance (right-click a setting to go back to the code's value).
- The pipeline also arranges two features of its own, turned off so they don't stack on PostEffects.cs: "Game Grade" runs in Game views only and turns off at the Low tier; "Soft Vignette" needs the Medium tier and is stronger at High.
- The engine runs the pipeline, so Play Standalone runs it too.

## Scripts

Runtime scripts are everything under Assets except Editor folders.

- [Hello.cs](Scripts/Hello.cs): `[GameInit]`, `[GameUpdate]` and `[GameShutdown]` static hooks.
- [Spinner.cs](Scripts/Spinner.cs): `IComponentUpdate<T>`, a per-object `OnUpdate`, and a `FloatCurve` field (curve editor in the Inspector). See Spinning Cube and Sun.
- [RingSpinner.cs](Scripts/RingSpinner.cs): `OnUpdate` over the actor's children (`ActorTree.GetChildren`). See Tower Ring.
- [Orbiter.cs](Scripts/Orbiter.cs): orbits around the parent. `[InspectorButton]` methods, an `[Angle]` field and `IDrawGizmos` (draws its orbit in the Scene view). See Planet and Moon.
- [Bobber.cs](Scripts/Bobber.cs): `ComponentDataSet` + `IComponentDataUpdate`, ECS-style `OnDataUpdate`. See Bobbers and Blocky.
- [PlayerMover.cs](Scripts/PlayerMover.cs): game input. A `[Controls]` enum with `[Bind]` defaults and a component that reads [Controls/Player](Controls/Player.xcc) through `ControlProfile<T>` (polling plus a Jump callback). In play, WASD, the left stick or the D-pad move Player, Space or South jumps, Shift or Right Trigger sprints. Double-click the profile to open the Control Profile Editor. For local multiplayer, load the profile once per player and set `Gamepad` (0-3) on each, with `UseKeyboardMouse = false` for players without the keyboard; `Input.JoinPressed()` finds the pad that pressed a button.
- [AngleAttribute.cs](Scripts/AngleAttribute.cs): a `PropertyAttribute`; its drawer is [Editor/AngleDrawer.cs](Editor/AngleDrawer.cs).
- [Wave.cs](Scripts/Wave.cs): a struct with its own drawer, [Editor/WaveDrawer.cs](Editor/WaveDrawer.cs).
- [SceneLighting.cs](Scripts/SceneLighting.cs): creates the sun, two point lights and the environment at runtime.
- [PhysicsPlayground.cs](Scripts/PhysicsPlayground.cs): physics from code: a pyramid of crates and a Ball whose `Launcher` pushes it in `OnFixedUpdate` and logs its contacts (press Play; needs `"PhysicsModule": "xgPhysicsJolt"` in the engine config).
- [SoundWalk.cs](Scripts/SoundWalk.cs): plays an audio event from code at every step. See Walker in AudioRooms.
- [SoundDoor.cs](Scripts/SoundDoor.cs): a door that opens for a visitor. It knows nothing about sound. See Door in AudioRooms.
- [MoveBy.cs](Scripts/MoveBy.cs): a Step of a Choreo Graph as a class, with a live value and a signal. See GateShow.
- [Gate.cs](Scripts/Gate.cs): a function used as a Step, and a condition for a Pick. See Gate in ChoreoGraph.
- Render features:
  - [ColorAdjust.cs](Scripts/ColorAdjust.cs): a render feature with settings (`RenderFeature<TSettings>`, `[Setting]` ranges, defaults from the struct's constructor). Its pass shader is [pass.coloradjust.hlsl](Shaders/pass.coloradjust.hlsl).
  - [Vignette.cs](Scripts/Vignette.cs): another one, with `Vector2` and `Color` settings.
  - [FullscreenPass.cs](Scripts/FullscreenPass.cs): the fullscreen pass both use: read the view colour, draw into a new texture, copy it back.
  - [PassShader.cs](Scripts/PassShader.cs): loads a pass shader asset by its GUID for a feature.
  - [Bloom.cs](Scripts/Bloom.cs): a glow on the HDR colour: its own threshold pass ([pass.bloom.hlsl](Shaders/pass.bloom.hlsl)), then `builder.Downsample`, `Blur` and `Upsample` over a mip chain.
  - [PostEffects.cs](Scripts/PostEffects.cs): adds an instance of each with settings at `[GameInit]`, and again at `[GameReload]`.

A component that updates every frame is a class with a static `OnUpdate`:

```
[RequireComponent(typeof(Transform))]
public sealed class Spinner : Component, IComponentUpdate<Spinner>
{
    public float Speed = 45.0f;

    public static void OnUpdate(Spinner component, float deltaTime)
    {
        if (component.Transform is Transform transform)
            transform.LocalRotation = SampleMath.TurnY(transform.LocalRotation, component.Speed * deltaTime);
    }
}
```

## Editor scripts

Editor folders hold editor-only code that never ships in a game build: see [Editor/README.txt](Editor/README.txt).

## Kits

The project links two folder kits from `samples/SampleKits` (the Kits panel, Tools > View > Tool Windows > Kits, lists them; `ProjectSettings/Kits.json` records them). Each kit folder holds one `.xam`, which builds that folder into a DLL named after it.

- `xg.SampleKits.EditorTools` (Editor): adds Tools > Sample Kits > Editor Kit > Count Selected, which logs how many items are selected.
- `xg.SampleKits.Motion` (Runtime): the `Pulse` component. Add Component > Pulse on any actor, then press Play to see it grow and shrink.
