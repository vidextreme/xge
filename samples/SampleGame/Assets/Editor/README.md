# Editor scripts

Editor-only scripts go in any folder named **Editor** under Assets: this one, or `Assets/<Feature>/Editor`. They build into `<Name>.Editor.dll`, which only the editor loads, and can use the editor API (`xg.editor`, `xg.imui`).

Runtime scripts (everywhere else under Assets) can't use the editor API, and editor scripts never ship in a game build.

## What the scripts here show

- [ArrangeTool.cs](ArrangeTool.cs): an `[EditorTool]` with a ribbon GUI (**Tools > Sample > Layout**), plus a `[ToolButton]` with a `[ToolValidator]`. Select Bobbers (or several actors) in [Circus](../Scenes/Circus.xcs), activate **Arrange**, pick a shape and press **Apply**.
- [AngleDrawer.cs](AngleDrawer.cs): a `[CustomPropertyDrawer]` for an attribute. Every `[Angle]` field gets a draggable dial, such as Phase on an [Orbiter](../Scripts/Motion/Orbiter.cs).
- [WaveDrawer.cs](WaveDrawer.cs): a `[CustomPropertyDrawer]` for a type. Every `Wave` field gets a plot, such as the data of a [Bobber](../Scripts/Motion/Bobber.cs).
- [OrbiterPreview.cs](OrbiterPreview.cs): an `IComponentPreview`, an extra Inspector card under each Orbiter. Select Planet to see it.

## Reading game components

Editor scripts see game components from another load context: read and write them through `SerializedProperty` or `SerializedObject`, not by casting.

Inspector buttons for game methods need no editor code: see `[InspectorButton]` in [Orbiter.cs](../Scripts/Motion/Orbiter.cs).
