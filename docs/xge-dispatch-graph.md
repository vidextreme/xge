# Dispatch Graph

> Status: working (2026-12). See [Actors and Components](xge-components.md) for update functions and data updates.

The Dispatch Graph sets **the order your update functions run in**, and which of them may use several processor cores. You make named groups, link them by what runs after what, and name the group in code.

A graph is an asset (`.xgx`). The project has a **default** one, and [a scene can have its own](#one-graph-per-scene), which replaces it. Without any graph there is one group, **Default**, and everything runs in it in the order it was added.

| Section | For |
| --- | --- |
| [Quick start](#quick-start) | Two groups in a minute |
| [The frame](#the-frame) | Where Before Physics and After Physics are |
| [One graph per scene](#one-graph-per-scene) | A different order for some scenes |
| [In code](#in-code) | Attributes, extra update functions, calls between groups |
| [Parallel groups](#parallel-groups) | Several cores, and what is allowed there |
| [The panel](#the-panel) | Tools, links, missing groups |
| [C++ steps](#c-steps) | Native modules |
| [Built games](#built-games) | What travels with the game |
| [See it in the sample](#see-it-in-the-sample) | Two scenes with big crowds |
| [Check it](#check-it) | Test projects and settings |

---

## Quick start

1. Open **Dispatch Graph** from the Window menu. Choose **New...** and give the graph a name.
2. Choose it as **Default Graph** in Project Settings > Dispatch, for every scene, or as **Dispatch Graph** in one scene's settings.
3. **Add Group**, name it `Gameplay`. Add another one, `AI`.
4. Drag a link from `Gameplay` to `AI`: AI now runs after Gameplay.
5. Name the groups in a script:

```csharp
using xg;

namespace MyGame
{
    [DispatchGroup("Gameplay")]
    public sealed class Player : Component, IComponentUpdate<Player>
    {
        public static void OnUpdate(Player self, float dt) { }
    }

    [DispatchGroup("AI")]
    public sealed class Enemy : Component, IComponentUpdate<Enemy>
    {
        public static void OnUpdate(Enemy self, float dt) { }
    }
}
```

6. **Save**. Every Player now updates before the first Enemy.

---

## The frame

You decide the order inside two **flows**. The rest of the frame stays where it is.

| Part of the frame | Who sets the order |
| --- | --- |
| Input | The engine |
| **Before Physics** | You. `OnUpdate` runs here unless its group is in After Physics |
| Fixed steps and physics | The engine. `OnFixedUpdate` functions follow the order of their groups |
| **After Physics** | You. A good place for cameras that follow physics bodies |
| Transforms and rendering | The engine |

A group belongs to one flow, and links stay inside a flow. A link means **all of the first group finishes before the second starts**. Links can't form a circle; the editor refuses the one that would close it.

---

## One graph per scene

A crowd scene needs other groups than a menu. Give it its own graph: select the scene in the Hierarchy and set **Dispatch Graph** in the Inspector.

| Rule | |
| --- | --- |
| A scene's graph replaces the project's | Nothing is merged. Groups you need in both must be in both |
| One graph runs at a time | With several scenes loaded, [the same rules as for the pipeline and mood](xge-scenes.md#scene-settings) decide: Override beats Retain Current, then the higher Priority, then the scene loaded last. Only scenes with a graph count |
| The switch happens between two frames | Loading or unloading a scene never changes the order in the middle of a frame |
| Calls that wait for a group | They move to the group with that name. If the new graph has none, they run right away |

The Console logs one line for every switch. Timings and Race Check findings start over.

---

## In code

### Pick a group

`[DispatchGroup("Name")]` goes on a class, a single function, or both. The function's own wins over the class's. Without either, a function runs in Default.

### More than one update function

A component can have extra update functions, each in its own group. Mark them `[Tick]`. They can be instance or static, and private.

| On a function | The engine calls it | When |
| --- | --- | --- |
| `[Tick]` | Once per frame | In the class's group, or Default |
| `[Tick, DispatchGroup("AI")]` | Once per frame | When AI runs |
| `[DispatchGroup("AI")]` | Never by itself, only for each `Dispatch.Call` | When AI runs |

`OnUpdate` needs no `[Tick]`. A tick is a frame here, not a fixed step. In the same group, `OnUpdate` runs first, then the `[Tick]` functions as written in the class.

```csharp
using xg;
using xg.math;

namespace MyGame
{
    [DispatchGroup("Gameplay")]
    public sealed class Guard : Component, IComponentUpdate<Guard>
    {
        private Vector3 _position;
        private float _mood;

        public static void OnUpdate(Guard self, float dt)
        {
            if (self.Transform is { } transform)
                self._position = transform.Position;
        }

        [Tick, DispatchGroup("AI")]
        private void Think(float dt)
        {
            _mood += _position.X * dt;
            Dispatch.Call(Move, this, new Vector3(0.0f, _mood, 0.0f));
        }

        [DispatchGroup("Animation")]
        private static void Move(Guard self, Vector3 step)
        {
            if (self.Transform is { } transform)
                transform.Position += step;
        }
    }
}
```

### Call a function of another group

```csharp
Move(self, step);                  // a normal call: runs now
Dispatch.Call(Move, self, step);   // runs when Move's group runs
```

- A group that is still to come runs the call in this frame. One that has started or finished runs it in the next frame.
- Calls run on the main thread at the start of their group, in the order they were made.
- A call to a destroyed component is dropped. So is one to a group that is turned off, which is logged once.
- For thousands of calls a frame use a static function as above. `Dispatch.Call(self.Move, step)` works too, but allocates memory for every call.

### When the group doesn't exist

The graph in use may not have the group you name, because of a typo or because the scene has another graph. Your code still works:

| | What happens |
| --- | --- |
| An update function (`OnUpdate`, `[Tick]`) | Runs in Default |
| `Dispatch.Call` on the main thread | Runs at once, like a normal call |
| `Dispatch.Call` from a Parallel group | Runs on the main thread as soon as the calling function has finished for all instances |
| A function that calls itself this way | The inner call waits for the next frame, so it can't go on forever |

Each case logs one warning per function and graph. A group that exists but is turned off is different: calls to it are dropped.

---

## Parallel groups

Turn on **Parallel** for a group, and its functions may run on several cores, with the instances split between them. Nothing changes in code.

```text
Gameplay (main thread)  reads transforms into fields
   |
AI (Parallel)           thinks, on all cores
   |
Animation (main thread) writes the results to the engine
```

- All instances finish before a linked group starts.
- With few instances (up to 64) the engine stays on the main thread.
- Groups without a link between them may overlap when one of them is Parallel. Two functions of one component type never do.
- The result doesn't depend on the number of cores, as long as a function follows the rules below.
- Default can't be Parallel. `OnFixedUpdate`, `[GameUpdate]` functions and calls from `Dispatch.Call` always run on the main thread.

| In a function of a Parallel group | |
| --- | --- |
| Read and write fields of its own component | Yes |
| `Dispatch.Call`, `ScriptRuntime.SendMessage`, `Debug.Log` | Yes. Calls and messages are delivered later, in instance order |
| `Transform`, creating or destroying actors, adding components | No, it throws. Use `Dispatch.Call` |
| Physics and navigation queries, input | No, it throws. Read them in an earlier group |
| Write a static field | Not safe. The script build warns (`XGD001`) |
| Write a field of another component | Not safe. The script build warns (`XGD002`) |

The errors and warnings name the function and the group. The build warnings look at every graph of the project: a function counts as parallel when its group is Parallel in any of them, and the warning names those graphs. They look at the function and at functions of the same class it calls, not further, and appear with the next script build. **If something behaves oddly, turn Parallel off**: when the problem goes away, it comes from threads.

[Data updates](xge-components.md#data-updates-ecs-style-parallel) use several cores in any group. In a Parallel group, those that don't touch the same data also run at the same time.

---

## The panel

The panel shows the active scene's graph, or one you open yourself, by a double click in the Navigator for example. The header says which one it is, and in green who uses it now.

| Tool | Does |
| --- | --- |
| Save, Revert | Writes the `.xgx` file. Edits of the graph in use apply to the running editor at once, also before saving |
| New..., Open... | Makes a graph, or shows another one of the project |
| Follow Active Scene | Shows the graph of the active scene and changes with it. A scene without its own graph changes nothing. Opening a graph turns it off |
| Add Group, Rename, Remove | Edit the groups of this graph |
| Arrange | Lays the graph out by its links |
| Timings | Shows how long each group and function takes, in play mode |
| Race Check | Looks for functions of Parallel groups that disturb each other, in play mode |

When the panel changes to another graph and this one has unsaved changes, it asks: Save, Discard or Cancel. Cancel stays with this graph.

Timings and Race Check are about the graph in use, so they are off while you look at another one.

Select a group to see its settings (Enabled, Parallel, the flow), its functions, its links, and code to copy in C# and C++. Moving a group to the other flow removes its links. Every edit can be [undone](xge-undo.md).

**Change a group's icon** by clicking it in the group's heading, or with right-click > **Change Icon...**. Choose a built-in icon, with a tint if you like, or an image from a folder named `Icons` under Assets. Default keeps its icon.

**Missing Groups** lists functions that name a group this graph doesn't have. The card says [what happens to them](#when-the-group-doesnt-exist) and has a button that adds the group. Groups that another graph of the project has are only named, unless a function that wants one is running now.

### Flow Preview

The card at the bottom plays the order of the graph you see, also while no game runs and before you save. Every group takes one step, and groups that can run at the same time are below each other. The running group and the link to it are yellow, what has run is green.

| Button | Does |
| --- | --- |
| Play | Walks through the graph from Frame Start to Render |
| Next Step | Goes to what runs next |
| Back to the Start | Ends the preview |

It knows no times. How long everything really takes is in the Frame panel.

### Frame Threads

Open Window > General > **Frame** and choose **Threads** to see what the main thread and every worker did in the last frame of your game, and for which group. It measures while the game runs. When you pause or stop, the last frame of the game stays. Functions have the colour of their group. A **P** marks a Parallel group, and its light blue frame covers every thread it runs on.

![The threads of Pigeon Square](images/frame-panel-threads.png)

| Part | Shows |
| --- | --- |
| Frame Order | When each thread worked. The Groups row has the groups in the order they ran, in more than one row where they overlap |
| Busy Time | How much of the frame each thread worked, by group |
| Whole Frame | Also the parts before and after your groups, such as the modules and Render. **Other** is the main thread's time there that isn't measured step by step: the editor's interface and rendering, without the wait for the graphics card |
| Percent at the right | How much of the frame the thread was busy |
| Threads busy | The last 10 seconds, by group. The top of the graph means every thread was busy |
| Took, CPU Time, Threads | How long the group lasted, the work of all its threads added up, and how many threads that kept busy on average |
| Spread | How busy its least and its busiest thread were. Far apart means the work isn't spread evenly |

**This frame** is the measured time, **One after another** is what the same work takes on one thread. The line under the table says how long only the main thread worked. That is the time another Parallel group could save.

Zoom in to see the single functions and batches:

![Zoomed into the AI group](images/frame-panel-threads-zoom.png)

| Do | To |
| --- | --- |
| Wheel over the bars | Zoom at the cursor. Zooming in turns Live off, so the bars stand still |
| Drag, or Shift + wheel | Move sideways |
| Double-click, or Fit Frame | See the whole width again |
| Click a bar | Mark every run of that function |
| Click a group, in its row or in the table | Highlight that group |

- **Live** shows a newly measured frame about every 0.4 seconds. No two frames take the same time, so the bars move a little. Turn it off to hold a frame.
- **Follow Play** turns Live on when you press Play or Resume, and off when you pause, for every view of the Frame panel. Step shows the frame it runs.

The **CPU use** card above the views compares the whole processor with the main thread, over the last second. It is about the whole editor, your game included, and waiting doesn't count.

| Part | Shows |
| --- | --- |
| Big number, upper bar | How much of all threads is used. The mark is what one full thread would be |
| main, lower bar | How busy the main thread is |
| Amber | The main thread is full while the others have room. A Parallel group would help |

### Race Check

Turn it on while testing a game with Parallel groups. It runs a function several extra times with its instances in another order, undoes those runs, and compares.

| It reports | Fix |
| --- | --- |
| A field gets another value in another order | The function reads something another instance changes. Read it in an earlier group |
| A field of another component changes | Change it in a function called with `Dispatch.Call` |
| A static field changes | Keep it in the component, or use `Dispatch.Call` |

- Findings are in the Race Check card and, once each, in the Console.
- It only sees what runs while it is on, so "nothing found" isn't proof.
- A static counter changed with `Interlocked` is safe, but it is reported too.
- It makes the game slower and turns itself off with the editor. It isn't in built games.

---

## C++ steps

A native script module adds functions to a group with `DispatchGraph::AddStep` (`xgBase/public/xgDispatch.h`):

```cpp
#include "xgDispatch.h"

static void Gust(void* user, const xg::DispatchContext* context)
{
    *static_cast<float*>(user) += context->Dt;
}

void AddWind(xg::DispatchGraph* graph, uint32_t moduleId, float* time)
{
    xg::DispatchStepDesc step = {};
    step.Name = "Wind.Gust";
    step.Group = "Gameplay";
    step.Function = &Gust;
    step.User = time;
    graph->AddStep(moduleId, &step);
}
```

- A step with `Thread = DispatchThread::Worker` runs on workers. It names the data it reads and writes, and may touch nothing else.
- The steps go away with their module.
- A module's own `Update` joins a group with `dispatchgroup` in the [module table](xge-command-line.md).

---

## Built games

Every graph is built into the game, with the project's default and each scene's choice, so it runs in the same order as the editor. A game started from a config file can have a `DispatchSettings` table, either `{ "graph": "<.xgx guid>" }` or the groups themselves (`BeforePhysics` and `AfterPhysics` as in an `.xgx` file).

---

## See it in the sample

![Pigeon Square](images/sample-pigeon-square.png)

[SampleGame](xge-samplegame.md) has two scenes with a graph each: **PigeonSquare** (15,000 pigeons and a ball) and **FishAndShark** (9,000 fish and a shark). Thinking in a Parallel group takes a tenth of the time there. The [README of the sample](../samples/SampleGame/Assets/README.md#dispatch-graph) lists things to try: turn Parallel off, play the flow step by step, and make a mistake that Race Check finds.

![The graph and the Flow Preview of Pigeon Square](images/dispatch-pigeon-square.png)

---

## Check it

| Setting | For |
| --- | --- |
| `"JobWorkers": 1` in a config's `EngineConfig` | One worker thread instead of one per core. The results must be the same (0 = automatic) |
| `tools/verify/games/DispatchCheck.cs` | A test game: order, calls, thread checks, messages. Logs `[CHECK]` lines |
| `tools/verify/games/DispatchSwitch.cs` | A test game that loads scenes with other graphs. Logs `[CHECK]` lines |
| `tools/verify/games/DispatchWarnings.cs` | Every line where the script build must warn |
| `xgVerify dispatch` | The native checks |
