# SampleGame

A tour of the engine's features. Open [Scenes/Circus](Scenes/Circus.xcs), press **Play**, and select the actors named below. Links in this document select the asset they name.

## Scene groups (Hierarchy)

- **Parenting**: Sun > Planet > Moon. Child actors move with their parent. Props is a group nested in a group.
- **Archetypes**: Tower Ring is five actors driven by [Archetypes/Tower](Archetypes/Tower.xco), spun by their parent (`RingSpinner`). Blocky is a character archetype ([Characters/Blocky](Characters/Blocky/Blocky.xco)) that also has a `Bobber`.
- **Mesh Renderers**: built-in meshes with the default material, Red (from the DLCFun kit), [Blue](Materials/Blue.xcm) and [Tinted](Materials/Tinted.xcm). Tinted uses the project's own shader, [surface.tinted.hlsl](Shaders/surface.tinted.hlsl).
- **Scripts**: Spinning Cube (`OnUpdate`) and Bobbers (`OnDataUpdate`).
- **Render Textures**: Mirror Camera draws into [Mirror.xcr](RenderTextures/Mirror.xcr) (its Target is Render texture), and Mirror shows it through [Mirror.xcm](Materials/Mirror.xcm), whose shader ([surface.mirror.hlsl](Shaders/surface.mirror.hlsl)) flips it like a mirror.
  - The camera renders only while something reads the texture: clear the Mirror's Model and nothing does, so the camera is skipped.
  - Select Mirror.xcr to change its size or update mode and to see a live preview.
- **Mood Zones**: Global Look applies [Warm.xcl](Profiles/Warm.xcl) everywhere; Noir Zone is a box around the Mirror Camera with [Noir.xcl](Profiles/Noir.xcl) at a higher priority, so the mirror shows the room in black and white with a stronger, softer bloom.
  - A mood sets the look and the echo; select one to edit it. Window > General > Mood Map shows which moods are in use.
  - Volumes blend per camera.
- **Lights**: one of each type. Sunlight is Directional and Warm Light is a Point light, both with shadows; Cool Light is a Point light without. Tent Spot is a Spot light with shadows on Blocky, and Fill is Ambient. The scene's mood, [Circus.xcl](Moods/Circus.xcl), sets the sky, the ambient light and the fog.
- **Main Camera**: the Game panel and Standalone play render through it.

## Katamari Demo-see

Open [Scenes/MainMenu](Scenes/MainMenu.xcs) (the project's Start Scene) and press **Play** for the whole game, or [Scenes/KatamariDemoSee](Scenes/KatamariDemoSee.xcs) to start in level 1. Roll the ball over things smaller than it. They stick, the ball grows, and the gates open for a bigger ball.

- **Controls** ([Controls/Ball](Controls/Ball.xck)): WASD or the left stick rolls. Hold the right mouse button and move the mouse to look around, or use the arrow keys or the right stick. R or North goes back to the last checkpoint. Esc, P or Start pauses.
- **Course**: Play Mat, Climb, Gate A (1.6 m), Bumper Yard, Dark Hall, Gate B (2.4 m), Goal. The lamps on a gate turn green when the ball is large enough.
- **Dark Hall Mood** (group Lights) is a Mood Zone around the Dark Hall with the mood [Dark Hall](Moods/Dark%20Hall.xcl): violet fog, a stronger glow, darker edges and a long echo. It fades in over the last 3 m before the entrance. Select it to change the mood, and open Window > General > Mood Map to watch it take over.
- Hitting a wall hard knocks the last things off the ball. Falling puts it back at the checkpoint.
- **Game UI**: [Mainmenu](UI/Mainmenu.xui) is the title and the menu. The size, clock, messages, pause menu and results are in `UI/Ball`, on the actors of [Scenes/BallUI](Scenes/BallUI.xcs), which GameRunner loads next to every level. The look comes from [BallTheme](UI/BallTheme.xuw), the animations and buttons from the Choreo Graphs in `Choreo`.
- **UI sounds** are audio events on the UI bus (`UIMove`, `UIClick`, `UIOpen` and so on, clips in `Sounds/UI`). The graphs play them with the Steps Button Sounds and Play UI Sound. The pause menu holds the level's Audio Sources, so its own sounds are still heard.
- **Level 2**, Sky Factory, comes from the DLCFun kit and starts with Next Level. Without the kit the game ends after level 1.
- **Music**: each level has a Music actor (group Player), an Audio Source that plays a looping, streamed 2D event on the Music bus. Turn it down in the Audio Mixer.

## Physics

Open [Scenes/Physics](Scenes/Physics.xcs) and press **Play**: Ball rolls into a pyramid of crates and logs what it hits. Stop puts everything back. It needs `"PhysicsModule": "xgPhysicsJolt"` in the engine config, which is the default.

## Navigation

Open [Scenes/Navigation](Scenes/Navigation.xcs) and press **Play**: Guard, Lookout and Runner walk their routes with [Patrol](Scripts/Navigation/Patrol.cs). They go round the walls and Cart, up the ramp, and down Ledge Drop, which is a Nav Link.

- **Nav Surface** holds the baked navmesh. Move a wall, look at its Navmesh card, and press **Bake**.
- **Mud Patch** is a Nav Area that costs 4, so Runner goes round it. The cost is in Project Settings > Navigation.
- **Cart** has a Nav Obstacle: it cuts a hole in the navmesh wherever it is.
- Select Guard and drag the green target to test a path without playing.
- [Scenes/NavigationTopDown](Scenes/NavigationTopDown.xcs) does the same on the XY plane, for 2D from above. [Scenes/NavigationSideView](Scenes/NavigationSideView.xcs) jumps between ledges, for 2D from the side.

## Lights and Shadows

Open [Scenes/LightsAndShadows](Scenes/LightsAndShadows.xcs) and press **Play**: the camera tours a yard at sunset and the house in it. All eight lights cast shadows.

- **Outdoors**: Sunlight (Directional), Street Lamp (Spot) and Slatted Lantern (Point) stay still. Campfire (Point) flickers with [LightFlicker](Scripts/Rendering/LightFlicker.cs), and Searchlight (Spot) on the roof sweeps the yard with [Swing](Scripts/Motion/Swing.cs).
- **Indoors**: sunlight falls through the door and the windows. Pendant (Spot) swings over the table, and Wandering Lantern (Point) circles inside a ring of columns. Gallery Spot stays still, but the statue in front of it turns.
- **Bulbs** use [surface.glow.hlsl](Shaders/surface.glow.hlsl), which casts no shadow, so a light can shine from inside its bulb.
- **Main Camera** has [ViewTour](Scripts/Motion/ViewTour.cs), which moves between the children of Viewpoints. Move one to change the tour, or disable the component to stay in the yard.
- A view uses the first 8 lights that aren't Ambient. To add more, turn others off, as `NearestLights` does in Katamari Demo-see.

## Audio

Open [Scenes/AudioRooms](Scenes/AudioRooms.xcs) and press **Play** with the sound on. Walker walks from a concrete hall into a small closet and back, and carries the Audio Listener.

- **Mood Zones**: [Hall Reverb](Moods/Hall%20Reverb.xcl) has a long echo and [Closet Reverb](Moods/Closet%20Reverb.xcl) a very short one. Listen to the footsteps change at the door.
- **Audio Portal**: Doorway marks the opening. Door (`SoundDoor`) slides aside when Walker is near, and Radio behind it goes from muffled to clear. Select Radio during play to see its rays.
- **Walls**: Generator hums outside. The hall's red wall is [Wood](Physics/Wood.xcy), the others are [Stone](Physics/Stone.xcy) (Concrete), so it is heard best next to the red one.
- **Audio events**: SampleRadio and SampleGenerator are clips. SampleSteps picks one of three clips with a random pitch (Tools > Audio > Audio Events).
- **Mixer**: Radio plays on Music, the rest on Effects. Watch them in the Audio panel, or the total in the status bar.

## Choreo Graph

Open [Scenes/ChoreoGraph](Scenes/ChoreoGraph.xcs), double-click [GateShow](Choreo/GateShow.xgg) and press **Play**: two lanterns rise, the gate opens and Performer walks through while a lantern sinks again.

- **Performer** has the Choreo Driver: it fills the graph's slots with actors, and sets Gate Time to 1.5 instead of the graph's 1.
- **Finale** is a subpage: double-click it. Its Pick asks whether the gate is open.
- **Walk Through** shows its Halfway signal, which starts Lower the Lantern.
- Press **Preview** in the panel to try it without Play. Move By really runs there, Open Gate is acted out.

## Dispatch Graph

Two scenes with a big crowd show what a [Dispatch Graph](../../../docs/xge-dispatch-graph.md) is for: it sets the order of update functions, and lets groups of them run on all cores. Each scene has its own graph, set in its Scene Settings. Debug builds of the engine are slow with this many actors.

- [Scenes/PigeonSquare](Scenes/PigeonSquare.xcs), graph [PigeonSquare](Dispatch/PigeonSquare.xgx): 15,000 pigeons that fly up when the ball comes close. Roll it with the controls of the ball game, or wait and it rolls by itself.
- [Scenes/FishAndShark](Scenes/FishAndShark.xcs), graph [FishAndShark](Dispatch/FishAndShark.xgx): 9,000 fish in three schools that part around a shark. Nothing to steer.

![Pigeon Square](../../../docs/images/sample-pigeon-square.png)

![Fish and Shark](../../../docs/images/sample-fish-and-shark.png)

Pigeon Square in the Dispatch Graph panel:

![Pigeon Square in the Dispatch Graph panel](../../../docs/images/dispatch-pigeon-square.png)

Things to try in Pigeon Square:

1. Press **Play**, open Window > General > Frame and choose **Timeline**. `Pigeon.Think` and `PigeonWings.Flap` are spread over the workers.
2. Open Window > General > Dispatch Graph, select the group **AI** and turn **Parallel** off. `Pigeon.Think` now takes the main thread about ten times as long. Turn it on again. No code changes, and the pigeons do exactly the same either way.
3. Press **Play** in the **Flow Preview** card to walk through the order of the graph.
4. Move the group **Followers** to Before Physics. The ring around the ball now trails behind, because it is placed before physics moves the ball.
5. Make a mistake: add `public int Thoughts;` to `Flock` and `_flock.Thoughts++;` to `Pigeon.Think`. Many pigeons would change the same number at once. The build warns about it, and **Race Check** finds it in play mode. `Flock.TakeOff` shows how to do it right, with `Dispatch.Call`.

In both scenes the crowd is thought out on all cores but moved on the main thread, because transforms belong to it. Main thread time of the update functions in milliseconds (Release build, 16 threads):

| | Parallel off | Parallel on |
|---|---|---|
| Pigeon Square: thinking | 14.2 | 1.4 |
| Pigeon Square: all updates | 22.1 | 8.8 |
| Fish and Shark: thinking | 10.2 | 1.0 |
| Fish and Shark: all updates | 14.5 | 4.8 |

## Texture density

Open [Scenes/DensityTest](Scenes/DensityTest.xcs) and turn on **Density Analysis** in the view popup of the Scene or Game panel. It works in every view mode, and without Play.

- Die and Die 2 (8 times the project's target), Block and Block 2, and Pillar get boxes: their textures are larger than they need. Ground, Crate, Wood Box, Stone and Tile are fine, and Plain has no texture.
- Switch between **Target** and **Neighbours** to compare with the project's target or with the objects around the same distance.
- The target is in **Project Settings > Rendering > Texture Density Target**. Set it to 1024 and only the dice stay marked.

## Render features

These show in the Scene and Game panels; there is no actor to select.

1. A bloom before the output transform.
2. A light colour adjustment.
3. A soft vignette.

All three are added by [PostEffects.cs](Scripts/Rendering/PostEffects.cs) when the scripts load.

[Pipelines/Showcase](Pipelines/Showcase.xgp) is the project's pipeline (**Project Settings > Rendering**): double-click it for the Pipeline Editor.
- The three effects from PostEffects.cs show there as "Added by Code". Select one to change its settings, which the pipeline stores and applies each time the scripts add the instance (right-click a setting to go back to the code's value).
- The pipeline also arranges two features of its own, turned off so they don't stack on PostEffects.cs: "Game Grade" runs in Game views only and turns off at the Low tier; "Soft Vignette" needs the Medium tier and is stronger at High.
- The engine runs the pipeline, so Play Standalone runs it too.

## Scripts

Runtime scripts are everything under Assets except Editor folders. Gameplay scripts are in `Scripts`, the others in a folder for what they are about: Audio, Common, Motion, Physics, Rendering and UI. The folders are only for order: every script keeps the namespace `SampleGame`.

- [GameRunner.cs](Scripts/GameRunner.cs): `[GameInit]`, `[GameUpdate]` and `[GameShutdown]` static hooks. Takes the ball game from the main menu to its levels and back, and opens its UI.
- [Spinner.cs](Scripts/Motion/Spinner.cs): `IComponentUpdate<T>`, a per-object `OnUpdate`, and a `FloatCurve` field (curve editor in the Inspector). See Spinning Cube and Sun.
- [RingSpinner.cs](Scripts/Motion/RingSpinner.cs): `OnUpdate` over the actor's children (`ActorTree.GetChildren`). See Tower Ring.
- [Orbiter.cs](Scripts/Motion/Orbiter.cs): orbits around the parent. `[InspectorButton]` methods, an `[Angle]` field and `IDrawGizmos` (draws its orbit in the Scene view). See Planet and Moon.
- [Bobber.cs](Scripts/Motion/Bobber.cs): `ComponentDataSet` + `IComponentDataUpdate`, ECS-style `OnDataUpdate`. See Bobbers and Blocky.
- The ball game (see Katamari Demo-see):
  - [RollingBall.cs](Scripts/RollingBall.cs): reads [Controls/Ball](Controls/Ball.xck) and pushes the ball in `OnFixedUpdate`.
  - [StickyBall.cs](Scripts/StickyBall.cs) and [Sticky.cs](Scripts/Sticky.cs): picking things up, growing, and losing things in a crash.
  - [BallCamera.cs](Scripts/BallCamera.cs): the 3rd person camera. It reads the look input every frame and follows in `OnFixedUpdate`, at the rate the ball moves.
  - [Checkpoint.cs](Scripts/Checkpoint.cs), [FallZone.cs](Scripts/FallZone.cs), [SizeGate.cs](Scripts/SizeGate.cs) and [Goal.cs](Scripts/Goal.cs): triggers.
  - [MovingObstacle.cs](Scripts/MovingObstacle.cs): kinematic walls and bars.
  - [BallHUD.cs](Scripts/UI/BallHUD.cs) and [MainMenu.cs](Scripts/UI/MainMenu.cs): the values the UI Documents show.
  - [BallMenus.cs](Scripts/UI/BallMenus.cs): the Steps and signals of their Choreo Graphs.
  - [NearestLights.cs](Scripts/Rendering/NearestLights.cs): keeps only the lights near the ball on, because a view uses at most 8 lights besides ambient ones.
- The Dispatch Graph scenes (see Dispatch Graph), in `Scripts/Dispatch`:
  - [Flock.cs](Scripts/Dispatch/Flock.cs), [Pigeon.cs](Scripts/Dispatch/Pigeon.cs) and [PigeonWings.cs](Scripts/Dispatch/PigeonWings.cs): a crowd that reads a copy of itself, so every pigeon can think on any thread. `Flock.TakeOff` is called from many threads with `Dispatch.Call`.
  - [School.cs](Scripts/Dispatch/School.cs), [Fish.cs](Scripts/Dispatch/Fish.cs) and [FishTail.cs](Scripts/Dispatch/FishTail.cs): the same with height, for fish. [Shark.cs](Scripts/Dispatch/Shark.cs) hunts them.
  - [ScareRing.cs](Scripts/Dispatch/ScareRing.cs): runs after physics. [IdleRoll.cs](Scripts/Dispatch/IdleRoll.cs): rolls the ball while nobody steers.
- [PlayerMover.cs](Scripts/PlayerMover.cs): game input. A `[Controls]` enum with `[Bind]` defaults and a component that reads [Controls/Player](Controls/Player.xck) through `ControlProfile<T>` (polling plus a Jump callback). In play, WASD, the left stick or the D-pad move Player, Space or South jumps, Shift or Right Trigger sprints. Double-click the profile to open the Control Profile Editor. For local multiplayer, load the profile once per player and set `Gamepad` (0-3) on each, with `UseKeyboardMouse = false` for players without the keyboard; `Input.JoinPressed()` finds the pad that pressed a button.
- [AngleAttribute.cs](Scripts/Common/AngleAttribute.cs): a `PropertyAttribute`; its drawer is [Editor/AngleDrawer.cs](Editor/AngleDrawer.cs).
- [Wave.cs](Scripts/Motion/Wave.cs): a struct with its own drawer, [Editor/WaveDrawer.cs](Editor/WaveDrawer.cs).
- [Launcher.cs](Scripts/Physics/Launcher.cs): physics from code: pushes its body in `OnFixedUpdate` and logs its contacts. See Ball in Physics.
- [Patrol.cs](Scripts/Navigation/Patrol.cs): sends a `NavAgent` from point to point with `MoveTo`. See Guard in Navigation.
- [SoundWalk.cs](Scripts/Audio/SoundWalk.cs): plays an audio event from code at every step. See Walker in AudioRooms.
- [SoundDoor.cs](Scripts/Audio/SoundDoor.cs): a door that opens for a visitor. It knows nothing about sound. See Door in AudioRooms.
- [MoveBy.cs](Scripts/MoveBy.cs): a Step of a Choreo Graph as a class, with a live value and a signal. See GateShow.
- [Gate.cs](Scripts/Gate.cs): a function used as a Step, and a condition for a Pick. See Gate in ChoreoGraph.
- Render features:
  - [ColorAdjust.cs](Scripts/Rendering/ColorAdjust.cs): a render feature with settings (`RenderFeature<TSettings>`, `[Setting]` ranges, defaults from the struct's constructor). Its pass shader is [pass.coloradjust.hlsl](Shaders/pass.coloradjust.hlsl).
  - [Vignette.cs](Scripts/Rendering/Vignette.cs): another one, with `Vector2` and `Color` settings.
  - [FullscreenPass.cs](Scripts/Rendering/FullscreenPass.cs): the fullscreen pass both use: read the view colour, draw into a new texture, copy it back.
  - [PassShader.cs](Scripts/Rendering/PassShader.cs): loads a pass shader asset by its GUID for a feature.
  - [Bloom.cs](Scripts/Rendering/Bloom.cs): a glow on the HDR colour: its own threshold pass ([pass.bloom.hlsl](Shaders/pass.bloom.hlsl)), then `builder.Downsample`, `Blur` and `Upsample` over a mip chain.
  - [PostEffects.cs](Scripts/Rendering/PostEffects.cs): adds an instance of each with settings at `[GameInit]`, and again at `[GameReload]`.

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

Editor folders hold editor-only code that never ships in a game build: see [Editor/README.md](Editor/README.md).

## Tags

The assets here and in the DLCFun kit carry tags from two groups. Edit an asset's tags from the Navigator's right-click menu; descriptions and colours are in **Project Settings > Tags**.

- **Where it's used** (blue): `circus`, `katamari`, `level2`, `physics_lab`, `audio_rooms`, `choreo_graph`, `lights_shadows`, and `shared` for more than one sample.
- **What it's for** (orange): `gameplay`, `rendering`, `audio`, `physics`, `motion`, `look`.

The star in the Navigator's toolbar has a few saved searches:

- `katamari gameplay`: assets with both tags.
- `katamari audio`: the sounds of the ball game.
- `+katamari +level2`: assets with either tag, so everything made for the ball game.
- `+circus +shared`: everything Circus uses.
- `rendering @type:shader`: `@type:` needs no tagging, the Navigator works it out.

## Kits

The project links two folder kits from `samples/SampleKits` (the Kits panel, Tools > View > Tool Windows > Kits, lists them; `ProjectSettings/Kits.json` records them). Each kit folder holds one `.xgk`, which builds that folder into a DLL named after it.

- `xg.SampleKits.EditorTools` (Editor): adds the Track Builder (builds a course piece by piece), Drop to Ground and Randomize to Tools > Sample Kits > Level, and Count Selected to Tools > Sample Kits > Editor Kit.
- `xg.SampleKits.DLCFun` (Runtime): extras for the game, as a DLC would add them. Level 2 of Katamari Demo-see (`Scenes/Level2` in the kit), its components (`BoostPad`, `Magnet`, `CrumblingTile`, `Shuttle`, `Pulse`) with their sounds, and the Red material, which Circus and Physics use. To build the game without it, turn the kit off in the build profile: the game then ends after level 1.

## Credits

Both music tracks are [CC0](https://creativecommons.org/publicdomain/zero/1.0/) (public domain), so credit is optional.

- Level 1: *Children's March Theme* by Cleyton Kauffman, from [OpenGameArt](https://opengameart.org/content/childrens-march-theme).
- Level 2: *Up in the Sky* by Memoraphile @ You're Perfect Studio, from [OpenGameArt](https://opengameart.org/content/up-in-the-sky).
- Font of the ball game: *Cherry Bomb One*, from [Google Fonts](https://fonts.google.com/specimen/Cherry+Bomb+One), under the [SIL Open Font License](Fonts/CherryBombOne.OFL.txt).
