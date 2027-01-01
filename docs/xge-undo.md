# Undo and the History panel

> Status: working (2026-12). See the [README](../README.md) for build steps and [Architecture](xge-architecture.md) for the editor's tools.

Everything you change in the editor can be undone: moving an actor, dragging a slider in the Inspector, renaming a file, adding a tag, editing a material, the audio mixer or a page of Project Settings. All of it goes into **one history**, in the order you did it.

| Section | For |
| --- | --- |
| [Use undo](#use-undo) | Keys, buttons and what one step is |
| [The History panel](#the-history-panel) | See every action and jump to any point |
| [What can be undone](#what-can-be-undone) | The full list, and what stays out |
| [When entries go away](#when-entries-go-away) | Why an action is no longer in the list |
| [Add undo to your own editor code](#add-undo-to-your-own-editor-code) | Rules and examples for new editor features |
| [Check it](#check-it) | Test steps without clicking |

---

## Use undo

| Action | Keys | Also in |
| --- | --- | --- |
| Undo | `Ctrl+Z` | Tools ribbon: Scene > History, and the History panel |
| Redo | `Ctrl+Shift+Z` | The same places |

The keys can be changed in **Project Settings > Shortcuts**. The ribbon group also shows the **Last Action**: the one Undo would reverse, with its time and what it belongs to.

**One action is one step.** A whole drag of a slider or a gizmo is a single step, not one for every pixel. So is a command that changes many things, such as moving ten selected actors.

**Selecting is a step too**, so Undo also takes you back to what you had selected.

**Undo and saving:** Undo changes what is open in the editor, not the saved file. If you undo a change that you already saved, the asset shows *Unapplied changes* again, and you save it once more to keep the older value.

![The Inspector with the friction set to 0.25, and after Undo](images/undo-inspector.png)

*Left: Friction of a physics material was changed to 0.25. Right: after `Ctrl+Z` it is 0.60 again and nothing is left to apply.*

## The History panel

Open it with **Window > General > History**.

![The editor with the History panel on the right](images/undo-editor.png)

![The History panel: six applied actions and two undone ones below them](images/undo-history.png)

- The oldest action is at the top. The **blue row with the arrow** is the last action that is applied.
- **Dimmed rows below it are undone.** Redo brings them back one by one. Doing something new removes them.
- **Double-click a row** to undo or redo everything up to it. **Initial State** at the top undoes everything.
- **Scope** shows what an action belongs to. The **Scope: All** button shows only one kind, and **Search** finds actions by name.
- The bin clears the history, after asking.

| Chip | What the action changed |
| --- | --- |
| `SEL` | The selection |
| `SCN` | A scene: actors, components, groups, scene settings |
| `AST` | An asset, a file, a mixer, a profile or a settings page |
| `EDT` | Anything else in the editor |

The history keeps the last 500 actions, or fewer when they are very large.

## What can be undone

| Where | What |
| --- | --- |
| Scenes | Creating, removing, moving, renaming and parenting actors, components and their values, groups, prefab instances and their overrides, the scene's Pipeline and Mood |
| Asset editors | Every value in the Material, Archetype, Prefab, Pipeline, Mood, Control Profile, UI Document, UI Theme and Choreo Graph editors |
| Import settings | Textures, models, fonts and audio clips |
| Other assets | Physics materials, render textures, script and asset tags |
| Audio | The mixer's buses, and audio events with their creation and removal |
| Navigator | Creating assets and folders, renaming assets, tags, bookmarks |
| Build Profiles | Every setting, adding, renaming and removing a profile, the active profile |
| Kits | Turning kits on or off and their settings, until you apply them |
| Project Settings | Every page, while the window is open |
| Prefabs | Convert to Prefab, Apply to Prefab, Save as Variant |

Not in the history:

- **Save, Apply and Save As.** The edits you made before them stay undoable.
- **Builds, bakes and script builds**, starting and stopping modules, installing or removing a kit, and the files a model's Extract writes.
- **How the editor looks:** panels, layout, the Scene view's camera, folded cards, searches.
- **Play mode.** Undo waits until you press Stop. The Choreo Graph Editor is the exception: its own changes can be undone during play.

## When entries go away

- **An asset editor closes**, or another asset is selected in the Inspector: that asset's edits leave the history, because the editor that held them is gone. Rebuilding the project's scripts can do this to an asset open in the Inspector too.
- **A scene is closed or another one is opened:** the history is cleared.
- **You do something new after an undo:** the undone actions below it are removed.

Undo never overwrites work it doesn't know about. If a file was changed by something else after the action (another program, a source control update), that step leaves the file as it is and the Console says why.

---

## Add undo to your own editor code

**A new editor feature isn't finished until it can be undone.** Pick the row that fits:

| Your feature | What to do |
| --- | --- |
| Changes actors or components of a scene | Nothing. Scenes are compared by themselves. Use `Group` to name the action |
| Edits something that is saved later (a draft) | Implement `IUndoDraft` and register it |
| Writes a file at once | Record it with `AssetUndo` |
| Anything else that is done at once | Record it with `Tools.Undo` |

### Name an action, or join several changes

```csharp
using (tools.Undo.Group("Align Actors"))
    foreach (Actor actor in actors)
        Align(actor);
```

Everything until the end of the block is one entry. `[ToolButton]` and `[ToolToggle]` methods already run inside a group with their label.

Labels are Title Case and say what happened to what: *Set Friction of Bouncy*, *Create Bus Boss*.

### Edited state: IUndoDraft

A draft hands over its whole state as text and can put it back. The undo system compares the text while you work and makes the entries, so there is nothing to call when a value changes.

```csharp
public sealed class WaveDraft : IUndoDraft
{
    public Wave Draft = new();

    public WaveDraft(string path)
    {
        Load(path);
        UndoDrafts.Add(this);
    }

    public string UndoName => "Wave";
    public string UndoKind => "Waves";

    public string? CaptureUndo() => JsonSerializer.Serialize(Draft);

    public void RestoreUndo(string state) => Draft = JsonSerializer.Deserialize<Wave>(state)!;

    public void Reload(string path)
    {
        Load(path);
        UndoDrafts.Settle(this);
    }
}
```

| Rule | Why |
| --- | --- |
| Add the draft **after** it is loaded | Its state at that moment is what the first edit is compared with |
| Equal states give equal text | Otherwise entries appear that nobody made |
| Saving doesn't change the state | Otherwise Save makes an entry. If it must, call `Settle` after it |
| Call `UndoDrafts.Settle` after a reload | A file that changed on disk isn't something the user did |
| Return null from `CaptureUndo` while it can't be edited | For example when its file can't be read |
| Call `UndoDrafts.Remove` when the editor closes | Its entries leave the history |

With JSON objects as state, labels come for free: a changed `maxVoices` becomes *Set Max Voices of ...*. Implement `DescribeUndo(before, after)` for a better one, and return null from it to fall back.

`IAssetDriver`, `IUnsavedDraft` and `ISettingsDriver` already include `IUndoDraft`. An asset editor or a list of unsaved work without undo **doesn't compile**, and they are registered together with their own lists. Asset editors keep the tags in the state with `UndoState.Write` and `UndoState.Read`.

**Project Settings pages** made with `SettingsFilePage` have undo without any code. A page with a driver of its own implements `CaptureUndo` and `RestoreUndo`; until it does, its edits aren't recorded.

### Things that are written at once

`AssetUndo` is part of the engine's editor. It covers files:

| Call | For |
| --- | --- |
| `AssetUndo.Created(path)` | After you made an asset or a folder |
| `AssetUndo.Rename(path, name)` | Renames, instead of the asset database's own |
| `AssetUndo.Overwrite(label, path, write)` | Writing over an asset or its import settings |
| `AssetUndo.File(label, path, write)` | A project file outside `Assets` |
| `AssetUndo.Record(label, name, undo, redo)` | Anything else about an asset |

From a project's own editor scripts, record both directions yourself:

```csharp
Tools tools = Subsystem.Get<Tools>()!;
int before = board.Columns;
board.Columns = 8;
tools.Undo.Record("Set Columns", () => board.Columns = before, () => board.Columns = 8);
```

If the undo or redo can't be done safely, throw an exception with the reason. It is written to the Console, and the rest of the entry still runs.

## Check it

`XG_UI_TEST_UNDO` runs steps in the editor and writes the result of each to the log. Use a copy of a project, because some steps write files.

```bash
XG_UI_TEST_UNDO="asset:Assets/Physics/Bouncy.xcy,set:Bouncy/content.friction=0.25,undo,redo,quit" ./xge.exe --project C:/Temp/SampleGame
```

| Step | Does |
| --- | --- |
| `asset:<path>` | Selects an asset, which opens it in the Inspector |
| `traits:<actor>=<bits>`, `layer:<actor>=<layer>` | Sets an actor's traits or layer |
| `header:<action>` | Presses a control in the Inspector's actor header, such as `press.Navmesh`, `remove.Flammable` or `set.2` (a layer) |
| `state:<actor>` | Logs an actor's traits, layer and Active |
| `openasset:<path>` | Opens a prefab, Choreo Graph, UI Document or UI Theme in its editor |
| `set:<name>/<member>=<JSON>` | Changes one value of an open draft |
| `undo`, `redo`, `jump=<n>` | Moves through the history |
| `roundtrip` | Puts every open draft's own state back and reports the ones that come out different |
| `open` | Opens the History panel |
| `quit` | Closes the editor |

The first lines of `editor/undo/UndoTest.cs` list all steps. For a new draft, run `roundtrip` with it open, then one `set`, `undo` and `redo`. Opening it must not make an entry.

| Part | Where |
| --- | --- |
| History, groups and steps | `xgEditorKit.Managed/undo/UndoSystem.cs`, `UndoSteps.cs`, `UndoTypes.cs` |
| Drafts and labels | `xgEditorKit.Managed/undo/UndoDrafts.cs` |
| Files | `xgEditor.CoreCLR/editor/undo/AssetUndo.cs` |
| History panel | `xgEditor.CoreCLR/editor/undo/HistoryPanel.cs` |
