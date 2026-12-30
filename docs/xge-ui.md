# Making game UI

> Status: first version (2026-12). See the [README](../README.md) for build steps, [Choreo Graph](xge-choreo-graph.md) for everything a graph can do, and [Components](xge-components.md) for the component API.

Game UI is made of three assets, each with one job:

| Asset | Answers | Edited in |
| --- | --- | --- |
| UI Document (`.xui`) | What is on the screen, where is it, and which values does it show? | UI Designer |
| UI Theme (`.xuw`) | How does it look: colors, fonts, and the styles of buttons, texts and panels? | UI Theme Editor |
| Choreo Graph (`.xgg`) | What happens when it opens, is used and closes, and in what order? | Choreo Graph Editor |

The **UIDocument** component on an actor shows a document in the game. C# does the game's part: it holds the values and does the work the graph asks for.

Try it: open `samples/SampleGame`, load `Assets/Scenes/MainMenu.xcs` and press **Play**. That is the title of Katamari Demo-see, and all of its UI is made as described here.

| | |
| --- | --- |
| ![The title: colored letters, a rolling ball in the O and "Press Any Button"](images/ui-katamari-title.png) | ![The main menu: Play, Levels and Quit](images/ui-katamari-menu.png) |
| ![The level: size and next gate at the top left, the clock at the top, keys at the bottom](images/ui-katamari-hud.png) | ![The results of a level over a sunburst](images/ui-katamari-complete.png) |

| Section | For |
| --- | --- |
| [Your first window](#your-first-window) | A reward window from start to finish |
| [Themes](#themes) | Tokens, styles and states |
| [Layout](#layout) | Making it fit every screen |
| [Values and events](#values-and-events) | Showing what scripts know, and calling them |
| [Graphs for UI](#graphs-for-ui) | Opening, closing, questions and pages |
| [A whole game: Katamari Demo-see](#a-whole-game-katamari-demo-see) | How the parts work together |
| [In the world and on textures](#in-the-world-and-on-textures) | Screens that are part of the level |
| [Rules of thumb](#rules-of-thumb) | What to put where |
| [When something doesn't happen](#when-something-doesnt-happen) | Common causes |

---

## Your first window

We make a window that shows a reward. It slides in, **Collect** adds the coins, and it slides out again.

![The finished window: Treasure Found, +250 and a gold Collect button](images/ui-reward.png)

New assets come from the Navigator's right-click menu, or from **Scene > Assets** in the Tools panel. Each asks for a name first.

### 1. The theme

Choose **Create UI Theme** and name it `Adventure`. Double-click it to open the UI Theme Editor.

![The UI Theme Editor: tokens and styles on the left, the states of a button in the middle, the style's values on the right](images/ui-theme-editor.png)

A new theme starts with a set of tokens and styles, so there is something to work with.

1. Under **Tokens**, add the colors `Gold` (`#f2b632`) and `Deep Gold` (`#c98a12`). Set `Panel` to `#1b2a44` and `Corner` to 18.
2. Under **Styles**, add `Button.Gold`, based on `Button.Main`. Set its **Fill** to the token `Gold`. Choose **Hover** at the top and make the fill lighter, then **Press** with `Deep Gold`.
3. Add `Text.Coins`, based on `Text.Title`, with the color `Gold` and a larger text size.
4. Give `Text.Coins` a state of its own named `Big`, with an even larger text size. The next steps turn it on for large rewards.

The middle shows every state at once. An amber mark means that the style sets the value itself and doesn't take it from the one it is based on.

### 2. The script

The window needs values to show, signals for its flows and one Step for the game's part. This goes in `RewardWindow.cs`:

```csharp
using xg;
using xg.ui;

[Signal]
public enum RewardSignalID
{
    Closing,
    Back,
    Collect,
}

[RequireComponent(typeof(UIDocument))]
public sealed class RewardWindow : Component
{
    [Range(1, 1000)]
    public int Reward = 250;

    public static int Coins { get; private set; } = 1000;

    public string Title => Reward >= 500 ? "Great Find!" : "Treasure Found";
    public bool IsBig => Reward >= 500;

    [Step("Give Reward", Category = "Guide", Note = "Adds the reward to the player's coins")]
    public static void Give(SlotRef<UIDocument> document)
    {
        Coins += document.Object.Actor.GetComponent<RewardWindow>()!.Reward;
        Debug.Log($"The player has {Coins} coins");
    }
}
```

Nothing here looks up a text or a button. The document reads the public properties, and the graph calls the Step. `Closing` and `Back` are names the UI knows, see [Graphs for UI](#graphs-for-ui).

### 3. The document

Choose **Create UI Document**, name it `Reward` and double-click it. The UI Designer has the palette, the elements and the slots on the left, the canvas in the middle, and the selected element on the right.

![The UI Designer with the reward window selected](images/ui-designer.png)

With nothing selected, the right side shows the document. Set **Theme** to `Adventure`, and turn on **Modal** (what is below gets no input) and **Show Mouse**.

Then drag elements from the palette:

| Element | Type | Set |
| --- | --- | --- |
| Shade | Canvas, in Root | Anchor X and Y **Stretch**, a dark fill with 0.6 opacity |
| Window | Column, in Root | Anchor X and Y **Center**, Width **Fixed** 640, Height **Fit**, some padding and a gap, style `Panel.Glass` |
| Title | Text, in Window | Style `Text.Title` |
| Coins | Text, in Window | Style `Text.Coins` |
| Collect | Button, in Window | Style `Button.Gold`, Width **Fill**, Height 72 |

The column puts its children below each other and grows with them. A button without a text shows its name.

### 4. Values

Add the component `RewardWindow` as the type of the slot **Self**. Self is the actor that has the document, so the texts can now read from it:

- Title, **Text**: `{Self > RewardWindow.Title}`
- Coins, **Text**: `+{Self > RewardWindow.Reward}`
- Coins, **Style**: choose the state **Big** and set **On While** to `Self > RewardWindow.IsBig`

![The state Big of the coins, turned on by IsBig](images/ui-state.png)

You can type a path, or pick it from the list behind the link icon next to a value. To see real values on the canvas, choose an actor of the open scene for **Self** under **Slots**.

### 5. The graph

Press **Create Choreo Graph...** in the toolbar of the UI Designer. The graph opens in the Choreo Graph Editor. It runs in real time, so it also plays while the game is paused. Set its **Signals** to `RewardSignalID`.

The button is now called **Choreo Graph** and opens the graph again. **UI Document**, in the toolbar of the graph, brings you back. Drag one of the two windows to the side to see both at once.

In the UI Designer, select the button and set **Click** to **Send Signal > Collect**.

![Click sends the signal Collect](images/ui-event.png)

Then build these flows in the graph. For a graph of a UI Document, the left column also lists its **Elements**: drag one onto the page to get the Steps that fit it.

![The graph: Start brings the window in, Collect and Back lead to Close, Closing sends it out](images/ui-graph.png)

| Flow | Nodes |
| --- | --- |
| **Start** (the window opened) | **Animate** the Shade: Opacity from 0, 0.2 s, concurrent. **Animate** the Window: Opacity from 0 and Offset Y from 80, 0.3 s, ease Out Back. Then **Focus** Collect |
| **Collect** (the button) | **Give Reward**, then **Close UI** |
| **Back** (Esc, or B on a gamepad) | **Close UI** |
| **Closing** (it was asked to close) | **Animate** the Shade to Opacity 0, concurrent. **Animate** the Window to Opacity 0 and Offset Y 40 |

An Animate Step with only **From** comes in from there to where the element belongs. With only **To** it leaves. *Concurrent* means that the next node doesn't wait, so the shade and the window move together.

Open the **UI Preview** tab below the graph and press **Preview** to watch it. The tab shows the document while the nodes light up:

![The graph in preview: the nodes that ran are lit and the UI Preview shows the window](images/ui-graph-preview.png)

### 6. In the scene

Create an actor, add **UIDocument** and `RewardWindow`, and choose the document.

![The Inspector of the actor: the document, Open On Start, the space and the reward](images/ui-component.png)

With **Open On Start** the window opens when the game starts. To open it from a script, turn that off and call:

```csharp
GetComponent<UIDocument>()?.Open();
```

Press **Play**. The button has the focus, so Enter works as well as the mouse. Set **Reward** to 600 to see the other title and the larger number.

---

## Themes

**Tokens** are named values: colors, numbers and fonts. **Styles** use them, and elements use styles. Change the token `Gold` and every gold button follows.

| State | On while |
| --- | --- |
| Normal | Always, the others go on top of it |
| Checked | A toggle is on |
| Your own, such as `Big` | A binding or the Step **Set State** turns it on. Up to 8 |
| Focus | The keyboard or gamepad is on it |
| Hover | The mouse is over it |
| Press | It is held down |
| Off | It is disabled |

A state only holds what differs. When several are on, the lower one in this table wins.

![Button.Toy of Katamari Demo-see in all its states: the focused one is red, larger and tilted](images/ui-theme-katamari.png)

- Name styles `Type.Role`: `Button.Main`, `Text.Title`, `Panel.Card`.
- **Based On** makes a variant. It holds only its differences. A theme can be based on another theme as well.
- Give every button a clear **Focus** state. Players with a gamepad see nothing else.
- A value set on an element wins over its style, and gets an amber mark. **Apply to Style** moves it into the style, **Create Style...** makes a new one, and **Revert All** goes back.
- The theme comes from the UIDocument component, else from the document, else from **Project Settings > UI**.

---

## Layout

| Container | Places its children |
| --- | --- |
| Canvas | Freely, each by its own anchors |
| Row, Column | Next to or below each other, with a gap |
| Grid | In columns |
| Stack | On top of each other |
| Scroll | In an area that scrolls |
| List | One copy of a row per item of a C# list |

The usual way: a Canvas as the root, one container per part of the screen, and rows and columns inside. Anchor each part to where it belongs, for example the score to the top right. It then stays there on every screen.

| Size | Means |
| --- | --- |
| Fixed | As many pixels as it says |
| Fit | As large as its content |
| Fill | What its container has left |

- Sizes are pixels of the reference size (1920 x 1080 unless you change it), and the whole document scales with the screen.
- Give panels with changing numbers a **Fixed** width, otherwise they jump with every digit.
- **Safe Area** on an element keeps it away from notches and rounded corners.
- The designer's toolbar switches the resolution. Look at a wide one (3440 x 1440) and a 4:3 one before you call a screen done.
- The menu **Wrap in** puts a Row, Column, Stack or Canvas around the selected elements.
- **Save as UI Document...** turns a part into a document of its own. Use it in several places with the **Document** element, and change single values per place with **Add Override...**.

Texts can be in Arabic, Hebrew, Thai and Hindi too. Choose fonts for them under **Project Settings > UI > Fallback Fonts**, and turn on **Right to Left** in the document to mirror it. `Assets/Scenes/Languages.xcs` shows them.

---

## Values and events

A **binding** reads a public field or property once a frame: `Slot > Component.Member`.

| Where | Example |
| --- | --- |
| A value | Progress, **Value**: `Self > BallHUD.Share` |
| Inside a text | `+{Self > RewardWindow.Reward}`, or with a format: `{Self > Health.Current:0}` |
| A state | **On While**: `Self > BallHUD.IsBigEnough` |

- **Self** is the actor with the document. Add more slots for other actors, for example `Player`, and choose the actors in the UIDocument component.
- **Fallback** is shown while the slot is empty.
- Sliders, toggles and text inputs can write back, for an options menu.

Make one small component per screen that holds its values, ready to show. This is a part of the one behind the Katamari Demo-see HUD:

```csharp
public string Size { get; private set; } = "1.00 m";
public float Share { get; private set; }
public bool IsBigEnough { get; private set; }
public string Clock { get; private set; } = "0:00";
```

**Events** (Click, Hover and Focus of a button, Changed of a slider, toggle or text input) do one of two things:

- **Send Signal** starts a flow in the document's graph. Use it for nearly every menu button.
- **Call** runs a public method of a component. Use it for one action without a flow, such as opening a link.

From code:

```csharp
UIDocument menu = GetComponent<UIDocument>()!;
menu.Open();
menu.SendSignal(BallSignalID.Message);          // starts the flow of that Graph Signal
menu.Close();                                   // plays Closing first; CloseNow() doesn't
menu.Closed += () => Debug.Log(menu.Result);    // what Close UI said, e.g. "Confirmed"
```

---

## Graphs for UI

The graph of a document starts when it opens and ends when it has closed. A HUD that only shows values doesn't need one.

| Step | Does |
| --- | --- |
| Animate | Moves properties of an element. **Repeat** goes on for as long as it runs |
| Stagger Children | Animates each child of a container, one after the other |
| Focus | Gives an element the keyboard and gamepad |
| Wait for Input | Waits for a control, a click, or any key |
| Open UI | Opens another document and waits for its answer |
| Close UI | Closes the document, with a **Result** |
| Set State, Set Text, Set Number | Change an element |
| Show Element, Hide Element | Switch between pages |

Two signals work by their name:

- **Back** is sent by Esc, or B on a gamepad.
- **Closing** is sent when the document is asked to close, by a Step or from code. Put everything that has to happen at the end there: the animation, a sound, `Time.Scale` back to 1. Then no way of closing can skip it. The document closes when these flows are over, after 5 seconds at the latest.

This is the pause menu of Katamari Demo-see:

![The graph of the pause menu: the opening flow on the left, one flow per button, and Closing on the right](images/ui-pause-graph.png)

- **Start** freezes the game, holds its sounds, pops in the letters and the card, and gives **Resume** the focus last.
- **Resume** and **Back** share one Close node. **Checkpoint** and **Restart** call one Step of the game first.
- **Leave** opens a second document, "Leave the level?". Its answer **Confirmed** is a pin on the node, and leads to the main menu.
- **Closing** plays everything backwards and lets the time go on.

![The pause menu over the level](images/ui-katamari-pause.png)

Good to know:

- **Time: Unscaled** (the default of a new UI graph) keeps a menu moving while the game is paused. For a HUD choose **Game** and turn on **Game Time** in the document, so it pauses with the level.
- Put **Focus** at the end of the opening flow. An element can't take the focus before it has a place on the screen.
- For something that repeats, such as a pulsing "Press Any Button", set **Lives With** to the node it belongs to. It stops together with it.
- A Control Profile (`.xck`) in the document makes its controls active while the document is open. A pressed control sends the signal of its name.

---

## A whole game: Katamari Demo-see

| Screen | Document | Shows |
| --- | --- | --- |
| Title and menu | [Mainmenu.xui](../samples/SampleGame/Assets/UI/Mainmenu.xui) | Pages in one document, Wait for Input, a live 3D ball inside a letter |
| Size, clock and messages | [BallHUD.xui](../samples/SampleGame/Assets/UI/Ball/BallHUD.xui) | Bindings, own states, a message flow started from code |
| Pause | [BallPause.xui](../samples/SampleGame/Assets/UI/Ball/BallPause.xui) | Freezing the game, one flow per button |
| "Leave the level?" | [LeaveLevel.xui](../samples/SampleGame/Assets/UI/Ball/LeaveLevel.xui) | A question that answers with a Result |
| Results | [LevelComplete.xui](../samples/SampleGame/Assets/UI/Ball/LevelComplete.xui) | A turning sunburst, and a condition that picks which button gets the focus |

All of them use one theme, [BallTheme.xuw](../samples/SampleGame/Assets/UI/BallTheme.xuw). The HUD, the pause menu and the results are on actors of their own scene, `BallUI.xcs`, which the game opens next to every level. A level needs no UI of its own that way. The values come from [BallHUD.cs](../samples/SampleGame/Assets/Scripts/UI/BallHUD.cs).

For a small menu without a game around it, look at `Assets/Scenes/PauseMenu.xcs`.

---

## In the world and on textures

**Space** in the UIDocument component says where the document is:

| Space | For |
| --- | --- |
| Screen | Menus and HUDs, over the game's picture. **Order** says what is on top |
| World | A flat surface at the actor: a control panel, a name above a head. **Size** is in metres, **Pixels Per Metre** how fine it is |
| Texture | Drawn into a render texture that a material shows, for a monitor or a curved screen. Add a **UI Interaction Area** to the object so the pointer reaches it |

The mouse works on all three, and solid objects in front of a World or Texture document block it if you want. `Assets/Scenes/WorldUI.xcs` has a World panel and one on a texture.

---

## Rules of thumb

| You want to | Put it in |
| --- | --- |
| Change a color, a font or the look of a pressed button | The theme |
| Show a number, a name or a bar | A binding |
| Look different while something is true (low health) | A state of the style, turned on by a binding |
| Slide, fade or do things in an order | The graph |
| Change something in the game | A Step or a method in C#, called by the graph or an event |

- One owner per property. If a style changes the scale of a button on hover, don't animate the button's scale in the graph as well. Animate the panel around it.
- Animate Opacity, Offset, Scale and Rotation. Animating a width or padding makes the whole document find its layout again every frame.
- Keep it short: 0.15 to 0.3 seconds, and leave faster than you came.
- Try every screen with the keyboard only, and close it while it is still opening.

## When something doesn't happen

| What you see | Look at |
| --- | --- |
| A button does nothing | Its Click event, and whether the graph has a **Graph Signal** node of that name. The Console says so once |
| The keyboard doesn't move the focus | **Focus** has to come after the opening animation, not first |
| The menu stands still while the game is paused | The graph's **Time** has to be **Unscaled** |
| A text shows `{...}` or its fallback | The slot is empty, or the member isn't public. In the designer, choose an actor under **Slots** |
| It closes at once, without its animation | The leaving animation has to hang on **Closing**, not on the button's signal after Close UI |
| A row or column ignores its width | Set the width to **Fixed**. **Fit** takes the size of the content |
| A changed theme does nothing | The UIDocument component or the document may use another theme. A theme with its own copy of a style also keeps it: remove the copy to follow the theme it is based on |
| "Slot Self holds any actor" in the graph | Set the type of the graph's slot Self to **UIDocument**. **Create Choreo Graph...** does it for you |

## Files

| File | Holds |
| --- | --- |
| `.xui` | UI Document: elements, bindings, events, slots |
| `.xuw` | UI Theme: tokens and styles |
| `.xgg` | Choreo Graph |
| `.xck` | Control Profile |

All are readable JSON and work well with version control. Elements keep their id when you rename or move them, so graphs still find them.

## Not there yet

- A timeline with keyframes inside a graph node. Animate and Stagger Children cover movement until then.
- Sprite sheets and atlases for UI images.
