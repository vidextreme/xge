# Choreo Graph

> Status: first version (2026-12). See the [README](../README.md) for build steps, [Components](xge-components.md) for the component API and [Scenes](xge-scenes.md) for actors.

A Choreo Graph plays a performance of actors: a boss intro, a door that opens, a cutscene. The graph says **which Steps run and when**. What a Step does is C# code, so the graph stays small and readable.

Try it: open `samples/SampleGame`, load `Assets/Scenes/ChoreoGraph.xcs`, double-click `Assets/Choreo/GateShow.xcg` and press **Play**.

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

## Make and edit a graph

- **Scene > Assets > Create Choreo Graph**, or the Navigator's menu. Double-click a graph to open the **Choreo Graph Editor**.
- Right-click the page, or drag from a dot to an empty place, to add a node. Drag from a dot to a node to connect them.
- Drag a slot from the left onto a Step to make it act on that actor. A node with a problem gets a red broken frame, and the Inspector lists all issues.
- A **subpage** keeps a page tidy: a Terminus on the page plays it from its one Entry. Double-click the Terminus to go in, and Alt+Up to go back.
- Comments, notes under nodes, bookmarks, reroute points (double-click a wire), the minimap and the **Arrange** styles keep large graphs readable.
- Every change is an undo step. Undo also works in this panel during play.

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

## Play it

```csharp
ChoreoDriver driver = actor.GetComponent<ChoreoDriver>()!;
StepEnd end = await driver.Play(("Gate", gateActor));
```

**Play On Start** plays it without code. `Suspend` stands still, `Mute` goes on without output, `Stop` lets running Steps wind down and `StopNow` ends them at once.

## Preview and debug

- **Preview** plays the graph in edit mode on an actor of the open scene. Steps marked for preview run and the others are acted out. Ending it puts the scene back.
- The editor's **Play** runs the real thing. The panel then follows the running plays; a list picks which one is shown.
- **Play Log** lists what happened, **Active Flows** what runs now, and **Watch** the values you keep an eye on.
- A breakpoint pauses the game before its node starts.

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
