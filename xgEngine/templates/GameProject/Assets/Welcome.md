# Welcome to __NAME__

Your project is ready. This note shows how the project is laid out and a few habits that make building a game with the engine quick. It is an ordinary asset: edit it, keep it as your design notes, or delete it.

## Your project

- **Assets/** holds everything the game uses: scenes, scripts, materials, shaders, models and textures. The Navigator panel browses it.
- [Scripts/Hello.cs](Scripts/Hello.cs) is your first script. Any static method marked `[GameInit]` runs when the scripts load, and `[GameUpdate]` runs every frame.
- Any folder named **Editor** holds editor-only code (tools, drawers, previews) that never ships in a game build: see [Editor/README.txt](Editor/README.txt).
- **ProjectSettings/** holds the settings you share with your team; **UserSettings/** and **Library/** are personal and generated, so keep them out of source control (the project's `.gitignore` already does).

## Make something move

1. Create a scene: right-click in the Navigator, **Create Scene**.
2. Add an actor with the **+** button in the Hierarchy.
3. Write a component in a new `.cs` file under Assets:

```
using xg;
using xg.math;

namespace __NAME__
{
    [RequireComponent(typeof(Transform))]
    public sealed class Mover : Component, IComponentUpdate<Mover>
    {
        public float Speed = 1.0f;

        public static void OnUpdate(Mover component, float deltaTime)
        {
            if (component.Transform is Transform transform)
                transform.LocalPosition += new Vector3(component.Speed * deltaTime, 0.0f, 0.0f);
        }
    }
}
```

4. Save it. The scripts rebuild in the background and reload without restarting the editor, keeping your actors and their values.
5. Select the actor, open the **+** tab in the Inspector and add **Mover**.
6. Press **Play** in the toolbar. Values you change during play go back when you stop.

## Look and feel

- Right-click in the Navigator to create materials, shaders, scenes and folders. Double-click a material or a model to open its editor.
- Shaders are HLSL files: [Shaders/surface.tinted.hlsl](Shaders/surface.tinted.hlsl) is a small surface shader to copy from.
- Build reusable objects as **archetypes** (`.xco`): meshes, attachment points and components that you place in any scene.
- Post effects are render features written in C#; arrange them per project in a pipeline asset (**Project Settings > Rendering**).

## Work faster

- **Tune in the Inspector.** Public fields show up automatically. Decorate them with `[Range(0, 10)]`, `[Tooltip("...")]` or `[NotchTags("m/s")]`, and give your component an icon with `[ComponentIcon("Physics")]`.
- **Test buttons for free.** Mark a parameterless component method with `[InspectorButton]` and it becomes a button under the component's fields.
- **Iterate on scripts while the editor runs.** Keep the C# project open (**Assets > Open C# Project**) and just save; there is nothing to restart.
- **Find assets quickly.** Tag assets, filter the Navigator by tags or type (`@type:material`), and bookmark the folders and searches you use often.
- **Shape the editor to your work.** Dock panels where you like (the layout is remembered per project), and dismount a Tools ribbon group into a floating palette next to the Scene view.
- **Read the Console with filters.** Filter by level and source, collapse repeats, and click a message for its full text. Log from scripts with `Debug.Log`, `Debug.LogWarning` and `Debug.LogError`.
- **Automate the boring parts.** An editor script can add ribbon buttons (`[ToolButton]`), whole tools (`[EditorTool]`), custom field drawers (`[CustomPropertyDrawer]`) and Project Settings pages.
- **Keep notes next to the work.** Any `.md` file under Assets shows formatted in the Inspector, like this one. Links to other assets select them.

## Next steps

- Open the **SampleGame** project that comes with the engine for a tour of every feature, with a script for each.
- Organise big scenes with Hierarchy groups, and hide or lock actors while you work around them.
