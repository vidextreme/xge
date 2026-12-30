# Dispatch Graph

> Status: working (2026-12). See [Actors and Components](xge-components.md) for update functions and data updates.

The Dispatch Graph sets **the order your update functions run in**, and which of them may use several processor cores. You make named groups, link them by what runs after what, and name the group in code.

A project without groups of its own has one, **Default**, and everything runs in it in the order it was added.

| Section | For |
| --- | --- |
| [Quick start](#quick-start) | Two groups in a minute |
| [The frame](#the-frame) | Where Before Physics and After Physics are |
| [In code](#in-code) | Attributes, extra update functions, calls between groups |
| [Parallel groups](#parallel-groups) | Several cores, and what is allowed there |
| [The panel](#the-panel) | Tools, links, missing groups |
| [C++ steps](#c-steps) | Native modules |
| [Built games](#built-games) | What travels with the game |
| [Check it](#check-it) | Test projects and settings |

---

## Quick start

1. Open **Dispatch Graph** from the Window menu.
2. **Add Group**, name it `Gameplay`. Add another one, `AI`.
3. Drag a link from `Gameplay` to `AI`: AI now runs after Gameplay.
4. Name the groups in a script:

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

5. **Save**. Every Player now updates before the first Enemy.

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

The errors and warnings name the function and the group. The warnings look at the function and at functions of the same class it calls, not further, and appear with the next script build. **If something behaves oddly, turn Parallel off**: when the problem goes away, it comes from threads.

[Data updates](xge-components.md#data-updates-ecs-style-parallel) use several cores in any group. In a Parallel group, those that don't touch the same data also run at the same time.

---

## The panel

| Tool | Does |
| --- | --- |
| Save, Revert | The file is `ProjectSettings/Dispatch.json`. Edits apply to the running editor at once, also before saving |
| Add Group, Rename, Remove | Functions of a removed group run in Default |
| Arrange | Lays the graph out by its links |
| Timings | Shows how long each group and function takes, in play mode |
| Race Check | Looks for functions of Parallel groups that disturb each other, in play mode |

Select a group to see its settings (Enabled, Parallel, the flow), its functions, its links, and code to copy in C# and C++. Moving a group to the other flow removes its links. Every edit can be [undone](xge-undo.md).

**Change a group's icon** by clicking it in the group's heading, or with right-click > **Change Icon...**. Choose a built-in icon, with a tint if you like, or an image from a folder named `Icons` under Assets. Default keeps its icon.

**Missing Groups** lists functions that name a group the project doesn't have, a typo for example. They run in Default until the group exists, and the card has a button that adds it.

### Frame Timeline

Open the card at the bottom to see one frame: a row per thread and a bar per function. **This frame** is the measured time, **One after another** is what the same work takes on one thread.

| Button | Does |
| --- | --- |
| Live | Follows the running game |
| Play Frame | Holds the last frame and plays it slowly. The groups light up in the graph as they run |
| Next Step, Back to the Start | Move through the held frame |
| Whole Frame | Also shows the parts before and after your groups, such as the modules and Render |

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

The groups are built into the game, so it runs in the same order as the editor. A game started from a config file can have them in a `DispatchSettings` table with the content of `Dispatch.json`.

---

## Check it

| Setting | For |
| --- | --- |
| `"JobWorkers": 1` in a config's `EngineConfig` | One worker thread instead of one per core. The results must be the same (0 = automatic) |
| `tools/verify/games/DispatchCheck.cs` | A test game: order, calls, thread checks, messages. Logs `[CHECK]` lines |
| `tools/verify/games/DispatchWarnings.cs` | Every line where the script build must warn |
| `xgVerify dispatch` | The native checks |
