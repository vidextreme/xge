# Choreo Graph

> Status: first version (2026-12). See the [README](../README.md) for build steps, [Components](xge-components.md) for the component API and [Scenes](xge-scenes.md) for actors.

A Choreo Graph plays a performance of actors: a boss intro, a door that opens, a cutscene. The graph says **which Steps run and when**. What a Step does is C# code, so the graph stays small and readable.

Try it: open `samples/SampleGame`, load `Assets/Scenes/ChoreoGraph.xcs`, double-click `Assets/Choreo/GateShow.xcg` and press **Play**.

![The sample while it plays: the lanterns are up, the gate is open and the performer walks through](images/choreo-show.png)

| Section | For |
| --- | --- |
| [Your first graph](#your-first-graph) | A lantern that goes up and down, without code |
| [Make and edit a graph](#make-and-edit-a-graph) | The panel, its nodes and keys |
| [Write a Step](#write-a-step) | Your own Steps, conditions and signals |
| [Examples](#examples) | Copy and change: signals with details, the Blackboard, spawning, triggers, events |
| [Preview and debug](#preview-and-debug) | Trying a graph and finding out what it did |

---

## Pieces

| Piece | What it is |
| --- | --- |
| Choreo Graph (`.xcg`) | The asset: pages, nodes, wires, slots, Blackboard and signals |
| Choreo Driver | The component that plays a graph on its actor. It says which actors fill the slots, and which Blackboard values differ here |
| Step | A node that does work: a C# class, or a function marked `[Step]` |
| Step asset (`.xct`) | A Step with its values saved under a name, used by many nodes. A node can override single values |
| Slot | A named actor the graph directs. **Self** is the driver's actor and always the first. A slot can ask for a component |
| Blackboard | Named values of the graph that Steps read, and Set Value writes |

The first version ships **Wait** and **Event Broadcast** (calls what is subscribed to a key with `EventX<string>`). The others come from your project.

## Your first graph

This one raises a lantern, waits and lowers it again. It uses the **Move By** Step of SampleGame, so open that project and the scene `Assets/Scenes/ChoreoGraph.xcs`.

![Start, Raise Lantern, Wait and Lower Lantern](images/choreo-first-graph.png)

1. **Create the graph.** Choose **Scene > Assets > Create Choreo Graph**, name it `FirstShow` and double-click it in the Navigator.
2. **Add a slot.** Press **+** on **Slots** and name it `Lantern`. Select it and set its type to Transform in the Inspector. The graph now directs "a lantern", whichever one that is.
3. **Raise it.** Drag from the dot under **Start** to an empty place and choose **Move By**. In the Inspector, name it `Raise Lantern`, set **Slot** to Lantern and **Offset** to `0, 1.5, 0`.
4. **Wait.** Drag from the dot under Raise Lantern and choose **Wait**.
5. **Lower it.** Add another **Move By** after it, with the slot Lantern and the offset `0, -1.5, 0`. **Save**.
6. **Put it on an actor.** Select an actor in the scene and add a **Choreo Driver**. Choose the graph, put Left Lantern into the slot and turn on **Play On Start**.
7. **Try it.** **Preview** in the panel plays it right away. The editor's **Play** runs the game with it. The Console notes that Halfway was ignored: Move By sends that signal, and this graph has no signals. That is fine here.

The Choreo Driver is where a graph meets the scene. This is the one of the sample:

![A Choreo Driver with its graph, slots and Blackboard](images/choreo-driver.png)

The orange mark says that Gate Time differs from the graph on this actor. Two actors can share a graph and still have their own lanterns and times.

## Make and edit a graph

![The Choreo Graph Editor with the sample's graph](images/choreo-editor.png)

The left side has what belongs to the graph: pages, slots, Blackboard and signals. The page is in the middle, with what happened below it. The Inspector on the right shows what is selected.

- **Scene > Assets > Create Choreo Graph**, or the Navigator's menu. Double-click a graph to open the **Choreo Graph Editor**.
- Right-click the page, or drag from a dot to an empty place, to add a node. Drag from a dot to a node to connect them. The menu also lists the Steps of your project, by category, with the component each one needs.
- Drag a slot from the left onto a Step to make it act on that actor. A node with a problem gets a red broken frame, and the Inspector lists all issues.

  ![A node whose Step asset is missing](images/choreo-issue.png)

- A **subpage** keeps a page tidy: a Terminus on the page plays it from its one Entry. Double-click the Terminus to go in, and Alt+Up to go back.
- Comments, notes under nodes, bookmarks, reroute points (double-click a wire), the minimap and the **Arrange** styles keep large graphs readable.
- Every change is an [undo](xge-undo.md) step. Undo also works in this panel during play.

![The menu that adds nodes](images/choreo-create-menu.png)

| Key | Does |
| --- | --- |
| F9 | Breakpoint on the selected nodes |
| F10, F11 | Next Step, Continue |
| F, Home | Show the selected nodes, show all |
| B, 1 to 9 | Bookmark, go to a bookmark |
| M | Minimap |
| Ctrl+C, Ctrl+V, Ctrl+D, Del | Copy, paste, duplicate, remove |

### Compositions

| Node | Does |
| --- | --- |
| Sequence | Its branches one after the other |
| Selector | Its branches in order until one succeeds |
| Pick | One branch: by condition or at random |
| Parallel | All branches at once |
| Repeat | Its branch several times |
| Join | Waits for several flows |

A Step is **sequential** (the flow waits for it) or **concurrent** (the flow goes on at once). A Step that is still running ignores a second flow by default.

The sample's subpage **Finale** uses both. Pick asks whether the gate is open. If it is, the performer walks through, and half way the lantern is lowered without waiting:

![Pick with two branches, and a Step with a signal pin](images/choreo-signal-pin.png)

### One Step, many nodes

To use the same settings in several places, right-click a Step and choose **Save as Step Asset...**. Drag the asset from the Navigator onto a page to use it again.

![A node based on a Step asset, with its own Duration](images/choreo-step-asset.png)

This node follows the asset **Rise**, but takes 2.5 seconds. Only the marked value is its own; the others change with the asset. Right-click a value to **Revert** it or to **Apply to Asset**, which changes every graph that uses it.

### Values from the Blackboard

Right-click a value of a Step and choose **Read From Blackboard** to take it from an entry of the same type. The sample's Open Gate reads its seconds from **Gate Time**, and the Choreo Driver can set that per actor.

## Write a Step

**Create Script** (Scene > Assets, the Navigator or a slot's menu) writes the class. Public fields show in the Inspector.

```csharp
[Step("Move By", Category = "Sample", Note = "Moves the slot's actor", Preview = true)]
public sealed class MoveBy : Step<Transform>
{
    public Vector3 Offset = new(0.0f, 1.0f, 0.0f);
    public float Duration = 1.0f;

    private Vector3 _from;

    protected override void OnStart(SlotRef<Transform> slot) => _from = slot.Object.LocalPosition;

    protected override void OnUpdate(float deltaTime)
    {
        float t = MathF.Min(ElapsedTime / Duration, 1.0f);
        Slot.Object.LocalPosition = _from + Offset * t;
        if (t >= 1.0f)
            End();
    }
}
```

- `Step` acts on any actor. `Step<T>` needs a `T` on the slot's actor, and the editor warns about slots that don't ask for it.
- `End()` finishes the Step, `Fail()` finishes it as failed, `Continue()` lets the next Step start while this one keeps running.
- Also there to override: `OnInitialize`, `OnLateUpdate`, `OnReceiveMessage`, `OnSuspend`, `OnResume`, `OnMute`, `OnUnmute`, `OnTryEnd` (Stop asks it to wind down), `OnEnd` and `OnRelease`.
- Use `ElapsedTime`, `Context.Wait` and `Context.Random`, not global clocks: they follow Suspend and repeat with the same seed.
- `Preview = true` lets the Step really run in a preview. `[LiveValue]` shows a field while the graph plays.

A function can be a Step too. It ends when it returns:

```csharp
[Step("Open Gate", Category = "Sample")]
public static async Task Open(SlotRef<Gate> slot, StepContext context, float seconds = 1.0f)
{
    await context.Wait(seconds);
    slot.Object.SetOpen();
}

[Condition("Gate Is Open", Category = "Sample")]
public bool IsOpen() => _isOpen;
```

It may return `void`, `bool` (false = failed), `Actor` (goes into a slot), `Task`, `ValueTask` or `Operation`. A `[Condition]` returns `bool` and is used by Pick.

### Signals

Mark an enum with `[Signal]` and choose it as the graph's Signals.

- `Choreo.SendSignal(ShowSignal.Halfway)` in a Step fires that node's own pin for the value, when the node shows it.
- `Choreo.SendGraphSignal(...)`, or `driver.SendGraphSignal(...)` from game code, starts the **Graph Signal** nodes that wait for the value.
- Both take an optional `IContextObject` with details. A Step that the signal started reads it with `Context.TryGetSignal`.
- A graph has one signal enum. A value of another enum is ignored, with a warning in the Console.

## Play it

```csharp
ChoreoDriver driver = actor.GetComponent<ChoreoDriver>()!;
StepEnd end = await driver.Play(("Gate", gateActor));
```

**Play On Start** plays it without code. `Suspend` stands still, `Mute` goes on without output, `Stop` lets running Steps wind down and `StopNow` ends them at once.

## Examples

The first three belong to one graph. The lantern goes up and turns twice, each turn is counted, and an alarm from the game spawns a spark:

![The example graph while it plays: Spin with a signal pin, and a Graph Signal node](images/choreo-lantern.png)

The files need `using System.Threading.Tasks;`, `using XFG;`, `using xg;` and `using xg.math;`.

### A Step that sends signals with details

```csharp
[Signal]
public enum LanternSignal { TurnDone, Alarm }

public sealed class TurnInfo : IContextObject
{
    public int Number;
}

[Step("Spin", Category = "Lantern", Note = "Turns the slot's actor", Preview = true)]
public sealed class Spin : Step<Transform>
{
    [Range(1, 10)]
    public int Turns = 2;
    public float SecondsPerTurn = 1.0f;

    [LiveValue]
    public int Done;

    private Quaternion _from;

    protected override void OnStart(SlotRef<Transform> slot)
    {
        Done = 0;
        _from = slot.Object.LocalRotation;
    }

    protected override void OnUpdate(float deltaTime)
    {
        float turns = MathF.Min(ElapsedTime / SecondsPerTurn, Turns);
        Slot.Object.LocalRotation = _from * Quaternion.FromAxisAngle(new Vector3(0.0f, 1.0f, 0.0f), turns * MathF.Tau);
        while (Done < (int)turns)
            Choreo.SendSignal(LanternSignal.TurnDone, new TurnInfo { Number = ++Done });
        if (Done == Turns)
            End();
    }
}
```

In the graph:

1. Choose **LanternSignal** under **Signals** on the left.
2. Select the Spin node and tick **TurnDone** in its Inspector. The node gets a pin for it.
3. Wire the pin to what should happen on each turn.

### Read the signal and write the Blackboard

This function is the **Count Turn** node on that pin. The graph has a Blackboard entry `Turns` of the type Whole Number.

```csharp
public static class LanternSteps
{
    [Step("Count Turn", Category = "Lantern")]
    public static void CountTurn(SlotRef slot, StepContext context)
    {
        if (context.TryGetSignal(out IContextObject? about) && about is TurnInfo turn)
            context.Blackboard.Set("Turns", turn.Number);
        Debug.Log($"turns = {context.Blackboard.Get<int>("Turns")}");
    }
}
```

Names and types have to match the entry, otherwise the Console says so.

### Spawn an actor and use it later

```csharp
public static class SpawnSteps
{
    [Step("Spawn Spark", Category = "Lantern", GivesActor = true)]
    public static Actor SpawnSpark(SlotRef<Transform> slot) =>
        Actor.Create("Spark", slot.Object.Position, Quaternion.Identity);
}
```

Add a slot `Spark` with **Filled By** set to Step, and choose it in the node's **Put Result In**. Steps after it can then act on Spark like on any other slot.

### Wait for the end, and signal a running graph

```csharp
public sealed class LanternShow : Component
{
    public async Task Run()
    {
        ChoreoDriver driver = GetComponent<ChoreoDriver>()!;
        StepEnd end = await driver.Play();
        Debug.Log($"The show ended: {end}");
    }

    public void Alarm() => GetComponent<ChoreoDriver>()!.SendGraphSignal(LanternSignal.Alarm);
}
```

`Alarm` starts the **Graph Signal** node that waits for that value, next to whatever plays already. The outcome is `Finished`, `Failed` or `Stopped`.

### Start a graph from a trigger

Put this on a gate that has a trigger collider. It starts another actor's graph and fills the slot Gate with itself for this play only.

```csharp
public sealed class GateTrigger : Component, IPhysicsContacts
{
    public ComponentRef<ChoreoDriver> Show = new();

    public void OnTriggerEnter(in PhysicsContact contact, ActorID other) => Show.Value?.Play(("Gate", Actor));
}
```

A second visitor changes nothing while the graph plays. The graph's **While Playing** setting decides that; select nothing on the page to see it.

### Tell other code from a graph

Add an **Event Broadcast** Step with the key `lantern.ready`. Any code can listen, without knowing the graph:

```csharp
public sealed class LanternBell : Component
{
    private Core.Subscription<string, Action> _ready;

    protected override void OnAttached() => _ready = Core.EventX<string>.Subscribe("lantern.ready", Ring);
    protected override void OnDetached() => _ready.Dispose();

    private void Ring() => Debug.Log("The bell rings");
}
```

## Preview and debug

- **Preview** plays the graph in edit mode on an actor of the open scene. Steps marked for preview run and the others are acted out. Ending it puts the scene back.

  ![A preview, paused at a breakpoint](images/choreo-preview.png)

- The editor's **Play** runs the real thing. The panel then follows the running plays; a list picks which one is shown.
- **Play Log** lists what happened, **Active Flows** what runs now, and **Watch** the values you keep an eye on.
- A breakpoint pauses the game before its node starts. The Inspector's **Live Values** then show what the Step got, and the eye next to a value adds it to Watch.

  ![The game paused before a Step, with its live values](images/choreo-breakpoint.png)

**When something doesn't happen**, look in the Play Log first:

| You see | Because |
| --- | --- |
| The play never starts | A required slot is empty, or its actor lacks the component. The Console says which |
| "acted out" | The preview only waits for this Step. Give it `Preview = true` to run it, or use Play |
| "signal ..., which it doesn't show" | The Step sent a signal but the node has no pin for it. Tick it in the node's Inspector |
| A red broken frame | The Inspector's Issues section says what is wrong |

## Files

| Source | Built |
| --- | --- |
| `.xcg` | `Library/Data/ChoreoGraphs/<guid>.xdg` |
| `.xct` | `Library/Data/Steps/<guid>.xdj` |

Built games play the same files.

## Not there yet

- Time Limit, Invert, a graph inside a graph, and tracks
- Audio Event, Wait for Event and Spawn Prefab Steps
- Animation, VFX and Timeline Steps, which need those systems first
- Playing over a network
