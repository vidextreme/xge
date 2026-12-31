# SampleGame and the Sample Kits

> Status: current (2026-12). See the [README](../README.md) for build steps.

`samples/SampleGame` is a project with one scene per engine feature, and a small game that uses them together: **Katamari Demo-see**, where a ball rolls through an obstacle course and grows by everything that sticks to it. `samples/SampleKits` holds two kits that the project links: one adds a second level to the game, the other adds level building tools to the editor.

![The ball in level 1, covered in dice, mushrooms and blocks, on its way to the first gate](../samples/SampleGame/ProjectSettings/project-thumb.png)

| Section | For |
| --- | --- |
| [Open it](#open-it) | Starting the project |
| [The scenes](#the-scenes) | What each scene shows, and the guide that explains it |
| [Katamari Demo-see](#katamari-demo-see) | How the game works, script by script |
| [The sample kits](#the-sample-kits) | DLCFun and EditorTools |
| [Tutorials](#tutorials) | Five small changes to the game, from a new toy to a new level |
| [Find your way around](#find-your-way-around) | Folders, tags and editor scripts |

---

## Open it

Build the engine first, then:

```powershell
cd gameroot\bin
.\xge.exe --project ..\..\samples\SampleGame
```

Or add the folder in the Project Hub. The first start builds the scripts and assets, so it takes longer.

In the Navigator, open `Assets/Scenes`, double-click a scene and press **Play**. **Stop** puts everything back as it was.

`Assets/README.md` is the project's own tour. Select it in the Navigator to read it in the Inspector, where its links select the assets they name.

---

## The scenes

| Scene | Shows | Read more |
| --- | --- | --- |
| **MainMenu** | The game's title and menu, and the project's Start Scene | [Making game UI](xge-ui.md) |
| **KatamariDemoSee** | Level 1: physics, triggers, prefabs, controls, lights, a Mood Zone, sounds and music | [Below](#katamari-demo-see) |
| **BallUI** | The HUD, pause menu and results, opened by the game next to every level | [A whole game](xge-ui.md#a-whole-game-katamari-demo-see) |
| **Circus** | Parents and children, archetypes, materials, scripts, a mirror, Mood Zones, and every type of light | [Components](xge-components.md), [Archetypes](xge-archetype-editor.md), [Render textures](xge-rendergraph.md#render-textures) |
| **Physics** | A ball rolls into a pyramid of crates, and a chest with a hinged lid | [Physics](xge-physics.md) |
| **Navigation** | Guards walk their routes: around walls and a moving cart, up a ramp, down a ledge and past mud | [Navigation](xge-navigation.md) |
| **NavigationTopDown** | The same from above, on the XY plane | [Navigation](xge-navigation.md) |
| **NavigationSideView** | A runner jumps between ledges over Nav Links | [Navigation](xge-navigation.md) |
| **LightsAndShadows** | A camera tour of a yard and a house: eight still and moving lights, all with shadows | [Light shadows](xge-rendergraph.md#light-shadows) |
| **AudioRooms** | Echo, a door that lets sound through, and walls that muffle it | [Audio](xge-audio.md) |
| **ChoreoGraph** | A short scene directed by a graph: lanterns, a gate and a performer | [Choreo Graph](xge-choreo-graph.md) |
| **PigeonSquare** | A ball rolls through 15,000 pigeons that think on all processor cores | [Dispatch Graph](xge-dispatch-graph.md) |
| **FishAndShark** | 9,000 fish part around a shark, with a Dispatch Graph of their own | [Dispatch Graph](xge-dispatch-graph.md) |
| **PauseMenu** | A small pause menu that asks before it quits. P opens it | [Graphs for UI](xge-ui.md#graphs-for-ui) |
| **WorldUI** | A panel standing in the world, and one on a round screen | [In the world and on textures](xge-ui.md#in-the-world-and-on-textures) |
| **Languages** | Arabic, Hebrew, Thai and Hindi text, and a menu laid out from right to left | [Layout](xge-ui.md#layout) |

The project also adds its own bloom, colour adjustment and vignette to every view. They are render features written in C#, in `Assets/Scripts/Rendering`: see [Render features](xge-rendergraph.md#render-features).

---

## Katamari Demo-see

Open **MainMenu** and press Play for the whole game, or **KatamariDemoSee** to start in level 1.

| | Keyboard and mouse | Gamepad |
| --- | --- | --- |
| Roll | WASD | Left stick |
| Look around | Hold the right mouse button and move, or the arrow keys | Right stick |
| Back to the last checkpoint | R | North |
| Pause | Esc or P | Start |

**The rules**

- The ball picks up things up to 0.6 times its own diameter. Each one makes it grow by its volume, times 1.5.
- Anything bigger is an obstacle until the ball has grown enough.
- Hitting a wall at 5.5 m/s or faster knocks the last three things off.
- A gate opens for a ball of the right size. Its lamps show red, amber (80 % of the size) or green.
- Falling off puts the ball back at its last checkpoint, with everything on it.

All of these numbers are fields in the Inspector.

| Part | Script | What to learn from it |
| --- | --- | --- |
| Rolling | [RollingBall.cs](../samples/SampleGame/Assets/Scripts/RollingBall.cs) | Reading a Control Profile, and pushing a body in the [fixed update](xge-physics.md#fixed-updates). It rolls by torque, so floors made of ice are slippery |
| Sticking and growing | [StickyBall.cs](../samples/SampleGame/Assets/Scripts/StickyBall.cs), [Sticky.cs](../samples/SampleGame/Assets/Scripts/Sticky.cs) | [Contacts and triggers](xge-physics.md#contacts-and-triggers), and making actors while playing |
| Camera | [BallCamera.cs](../samples/SampleGame/Assets/Scripts/BallCamera.cs) | Following a body without jerking: it moves in the fixed update too. A ray keeps walls out of the way |
| Gates | [SizeGate.cs](../samples/SampleGame/Assets/Scripts/SizeGate.cs) | A trigger, a door that moves, and lamps found by the names of the children |
| Course | [Checkpoint.cs](../samples/SampleGame/Assets/Scripts/Checkpoint.cs), [FallZone.cs](../samples/SampleGame/Assets/Scripts/FallZone.cs), [Goal.cs](../samples/SampleGame/Assets/Scripts/Goal.cs) | Small triggers with one job each |
| Obstacles | [MovingObstacle.cs](../samples/SampleGame/Assets/Scripts/MovingObstacle.cs) | Kinematic bodies that push the ball, with their path drawn as a [gizmo](xge-components.md#gizmos) |
| Many lamps | [NearestLights.cs](../samples/SampleGame/Assets/Scripts/Rendering/NearestLights.cs) | A view uses at most 8 lights besides ambient ones, so only those near the ball are on |
| Dark Hall | No script | A [Mood Zone](xge-rendergraph.md#moods-and-mood-zones), the actor Dark Hall Mood. Its mood changes the fog, the ambient light, the glow and the echo. The look follows the camera and the echo the listener, both on Main Camera |
| Levels and menus | [GameRunner.cs](../samples/SampleGame/Assets/Scripts/GameRunner.cs) | Hooks without an actor, and [loading scenes](xge-scenes.md#runtime-loading) |
| UI | [BallHUD.cs](../samples/SampleGame/Assets/Scripts/UI/BallHUD.cs), [BallMenus.cs](../samples/SampleGame/Assets/Scripts/UI/BallMenus.cs) | Values for UI Documents, and Steps for their graphs |

The toys are [prefabs](xge-prefabs.md) in `Assets/Prefabs/Toy Room`. Pickup sounds, music and menu sounds are [audio events](xge-audio.md#clips-and-events).

---

## The sample kits

A **kit** is a folder of scripts and assets that several projects can share. A `.xgk` file in it says how it is built: its folder becomes one DLL, either for the **Runtime** (it ships with the game) or for the **Editor** (it never does). SampleGame links both sample kits in place, so a change in `samples/SampleKits` shows up in the project.

The **Kits** panel (**Assets > Kits...**) lists them, turns them on and off, and shows their settings and build errors.

### DLCFun: more game

`xg.SampleKits.DLCFun` is a Runtime kit that works like a DLC. It brings level 2, **Sky Factory**, with its materials, sounds and music. Finish level 1 or choose it under **Levels** in the main menu.

![Level 2, Sky Factory](images/sample-sky-factory.png)

Its components are listed in Add Component and work in any scene. They act on every moving Rigid Body and know nothing about the ball.

| Component | What it does | Needs |
| --- | --- | --- |
| **Boost Pad** | Throws a body along the actor's forward direction. Tilt it up for a jump pad | A Collider Shape set as trigger |
| **Magnet** | Pulls bodies within its radius. A negative Strength pushes them away | |
| **Crumbling Tile** | Shakes when touched, falls, and comes back after a while | A Collider Shape and a kinematic Rigid Body |
| **Shuttle** | Carries what stands on it between two points, with a rest at both ends | A kinematic Rigid Body |
| **Pulse** | Makes its actor grow and shrink | |

**The game doesn't need the kit.** `GameRunner` looks for the class [LevelPack](../samples/SampleKits/xg.SampleKits.DLCFun/LevelPack.cs) by name and takes the extra levels from its list. Without the kit there is no such class, and the game ends after level 1.

To build the game without it, take the kit out under **Kits** in the [build profile](xge-player.md#build-profiles). Its code is then left out, but its built assets are still copied. A finished game can't take in a kit later.

### EditorTools: building levels

`xg.SampleKits.EditorTools` is an Editor kit. It adds **Sample Kits** to the Tools panel:

| Tool | Group | What it does |
| --- | --- | --- |
| **Track Builder** | Level | Builds a course piece by piece: straights, ramps, turns and gaps, with walls, a material and a physics material |
| **Drop to Ground** | Level | Moves the selected actors down until they stand on the collider below |
| **Randomize** | Level | Turns the selected actors by a random angle and changes their size by up to 15 % |
| **Count Selected** | Editor Kit | Logs how many items are selected. The smallest example of a tool button |

What they make are ordinary actors, so a level doesn't need the kit to run.

---

## Tutorials

They build on each other, but each also works alone. To keep the original project as it is, copy the folders `samples/SampleGame` and `samples/SampleKits` next to each other somewhere else and open that copy.

### 1. Add a toy

1. Open **KatamariDemoSee**.
2. In the Navigator, open `Assets/Prefabs/Toy Room` and drag **Duck** into the Scene view, near the ball. It lands on the floor under the mouse.
3. Press **Play** and roll over it. The Console says what was picked up and how big the ball is now.

To make a toy of your own:

1. Choose **Scene > Actors > Create Actor** in Tools and name it.
2. Add a **Mesh Renderer** and pick a model and a material.
3. Add a **Collider Shape** around it and set its layer to **Sticky**. The camera looks through that layer.
4. Add **Sticky**. Leave Size at 0 to use the longest side of the collider.
5. Right-click the actor in the Hierarchy and choose **Convert to Prefab**, so you can place it many times. See [Making prefabs](xge-prefabs.md#making-prefabs).

The ball starts 1 m wide, so things up to 0.6 m stick right away. Give a toy a **Rigid Body** as well if the ball should be able to push it around first.

### 2. Write a mechanic

A fan that blows the ball aside. Right-click `Assets/Scripts` in the Navigator, choose **Create Script**, name it `Fan`, and replace its text with:

```csharp
using xg;
using xg.math;

namespace SampleGame
{
    // Blows every moving Rigid Body near it along the actor's forward direction (blue axis).
    [ComponentIcon("Move", Color = "#8FD3F4")]
    [ComponentDescription("Blows moving Rigid Bodies along the actor's forward direction.")]
    [RequireComponent(typeof(Transform))]
    public sealed class Fan : Component, IComponentFixedUpdate<Fan>, IDrawGizmos
    {
        [NotchTags("m")]
        public float Radius = 3.0f;

        [NotchTags("m/s²")]
        public float Strength = 15.0f;

        private readonly List<ActorID> _near = new();

        public static void OnFixedUpdate(Fan self, float fixedDeltaTime)
        {
            if (self.Transform is not { } transform)
                return;
            Vector3 wind = transform.Rotation.Forward() * self.Strength;
            Physics.OverlapSphere(transform.Position, self.Radius, self._near);
            foreach (ActorID actor in self._near)
                if (ComponentData.TryGet(actor, out RigidBodyData body) && body.MotionType == PhysicsMotionType.Dynamic)
                    Physics.AddForce(actor, wind, PhysicsForceMode.Acceleration);
        }

        public void OnDrawGizmos(in GizmoContext context)
        {
            if (Transform is not { } transform)
                return;
            Gizmos.Color = new Color(0.56f, 0.83f, 0.96f, context.IsSelected ? 1.0f : 0.4f);
            Gizmos.DrawWireSphere(transform.Position, Radius);
            Gizmos.DrawLine(transform.Position, transform.Position + transform.Rotation.Forward() * Radius);
        }
    }
}
```

1. Save the file. The editor builds the scripts and loads them without a restart; errors show in the Console.
2. Create an actor beside the track, add **Fan**, and turn the actor until the line points across the track.
3. Press **Play** and roll past it. Change Strength while playing to find a good value. Stop puts the old value back, so enter it again afterwards.

Forces belong in `OnFixedUpdate`, which always runs at the same rate. Use `OnUpdate` for looks and input. See [Behaviour updates](xge-components.md#behaviour-updates-crtp) and [Inspector attributes](xge-components.md#inspector-attributes-and-drawers).

### 3. Build a track

This one uses the EditorTools kit.

1. Choose **File > New Scene**.
2. In Tools, open **Sample Kits > Level** and turn on **Track Builder**.
3. Pick **Straight**, set Width and Length, and press **Add Piece**.
4. Pick **Turn Right** or **Ramp Up** and press **Add Piece** again. Each piece continues from the selected one, so to branch off, select an older piece first.
5. For ice, set **Surface** to `Assets/Physics/Ice` before adding a piece.
6. Place some toys above the track, select them all, and press **Randomize**, then **Drop to Ground**.

The tools are good examples to copy from: [TrackBuilder.cs](../samples/SampleKits/xg.SampleKits.EditorTools/TrackBuilder.cs) is a tool with its own fields, [DressingTools.cs](../samples/SampleKits/xg.SampleKits.EditorTools/DressingTools.cs) has buttons that act on the selection.

### 4. Add a level

The quickest start is a copy of level 1, which already has a ball, a camera, checkpoints and a goal.

1. Open **KatamariDemoSee**, choose **File > Save Scene As...** and name the copy `Level3`.
2. Select **Goal** and set its **Level** to 3. Change the course as you like, and save.
3. Open `Level3.xcs` in a text editor and copy the `guid` under `meta` near the top, not the one under `items`.
4. Add it to [LevelPack.cs](../samples/SampleKits/xg.SampleKits.DLCFun/LevelPack.cs) in the DLCFun kit, with a name for the menus:

```csharp
public static readonly string[] Levels =
{
    "638224054a525276a2c32ae28b681188", // Scenes/Level2.xcs
    "<the guid of Level3.xcs>",
};

public static readonly string[] Names =
{
    "Sky Factory",
    "Windy Room",
};
```

Level 2 now ends with **Next Level**. While you build the level, open its scene and press Play: the HUD and the pause menu are loaded next to it.

- The **Levels** page of the main menu has one button per level. To list the third one, add a button in [Mainmenu.xui](../samples/SampleGame/Assets/UI/Mainmenu.xui) and a flow in its graph, like those of Level 2.
- This scene stays in the project. A scene inside the kit, like Level 2, can't use the project's prefabs, because a kit doesn't know the projects that use it.

### 5. Make your own kit

1. Choose **Assets > Kits...**, press **+** and choose **Create Kit Folder...**.
2. Enter a Kit Name such as `xg.Kits.Weather` and a Destination Folder.
3. Under **Assemblies (.xgk)**, turn on **Runtime Assembly** for components and assets of the game, **Editor Assembly** for tools, or both. Press **OK**.
4. Put scripts into the folder. They are built when you save them, and their components are listed in Add Component.

To use a kit in another project, choose **From Folder...** in the same menu. For small examples to start from, see [Pulse.cs](../samples/SampleKits/xg.SampleKits.DLCFun/Pulse.cs) (a component) and [SampleKitTools.cs](../samples/SampleKits/xg.SampleKits.EditorTools/SampleKitTools.cs) (a tool button).

A kit's scripts can't use the project's scripts. When the game should work without a kit, find the kit's part by name, as `GameRunner` does with `LevelPack`.

### More tutorials

- [A reward window](xge-ui.md#your-first-window): game UI from start to finish
- [Your first graph](xge-choreo-graph.md#your-first-graph): directing actors with a Choreo Graph
- [Audio quick start](xge-audio.md#quick-start): a first sound in the world
- [A render feature in C#](xge-rendergraph.md#a-feature-in-c): your own effect on the picture
- [Building a game](xge-player.md): a folder that runs without the editor

---

## Find your way around

| Folder in `Assets` | Holds |
| --- | --- |
| `Scenes` | The scenes above |
| `Scripts` | Gameplay at the top, the rest by topic: Audio, Common, Motion, Physics, Rendering, UI |
| `Editor` | Editor scripts, which never ship: an arrange tool, two property drawers and a component preview. See its [README](../samples/SampleGame/Assets/Editor/README.md) |
| `Prefabs`, `Archetypes`, `Characters` | Things to place |
| `UI`, `Choreo`, `Controls` | UI Documents and themes, graphs, and Control Profiles |
| `Materials`, `Shaders`, `Physics`, `Moods`, `Profiles`, `Pipelines` | Looks and surfaces |
| `Sounds`, `Fonts`, `Icons` | Media |

**Tags** help to find what belongs together: `katamari`, `circus` and so on say where an asset is used, `gameplay`, `audio` and so on what it is for. The star in the Navigator's toolbar has saved searches such as `katamari audio`. Descriptions are in **Project Settings > Tags**.

[Assets/README.md](../samples/SampleGame/Assets/README.md) lists every script with the actor that uses it, and the credits for the music and the font.
