Editor-only scripts go in any folder named "Editor" under Assets (this one, or Assets/<Feature>/Editor).
They build into <Name>.Editor.dll, which only the editor loads, and can use the editor API (xg.editor, xg.imui).
Runtime scripts (everywhere else under Assets) cannot reference the editor API, and Editor scripts never ship in a game build.

What the scripts here show:
  ArrangeTool.cs     [EditorTool] with a ribbon GUI (Tools > Sample > Layout), plus a [ToolButton] with a [ToolValidator].
                     Select "Bobbers" (or several actors), activate Arrange, pick a shape and press Apply.
  AngleDrawer.cs     [CustomPropertyDrawer] for an attribute: every [Angle] field (Orbiter.Phase) gets a draggable dial.
  WaveDrawer.cs      [CustomPropertyDrawer] for a type: every Wave field (a Bobber's data) gets a plot.
  OrbiterPreview.cs  IComponentPreview: an extra Inspector card under each Orbiter (select Planet).

Editor scripts see game components from another load context: read and write them through SerializedProperty or
SerializedObject, not by casting. Inspector buttons for game methods need no editor code: see [InspectorButton] in
Scripts/Orbiter.cs.
