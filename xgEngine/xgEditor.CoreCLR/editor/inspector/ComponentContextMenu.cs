// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The Inspector's component menu (right-click a component card header or its tab, or the card's menu button): Move
    // to Top/Up/Down/Bottom (display and saved order; Transform stays first), Open Script (project components only) and
    // Remove Component, after a Yes/No confirmation. Targets are the actor and the live component; the owner is the
    // Inspector's ComponentsDriver when there is one.
    public sealed class ComponentContextMenu : IContextMenuTool
    {
        public const string Source = "inspector.component";

        public string ContextMenuGroup => "Component";

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.Usable;

        public ToolUsability OnContextMenu(ContextMenuContext context) =>
            context.Source == Source && context.Targets.Length >= 2 && context.Targets[0] is ActorID ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public void OnContextMenuGUI(ContextMenu menu, ContextMenuContext context)
        {
            ActorID actor = (ActorID)context.Targets[0];
            object component = context.Targets[1];
            bool composed = ArchetypeDriver.IsCompositionActor(actor);
            Type type = component.GetType();
            ScriptLocator.ScriptFile? script = ScriptLocator.Find(type);
            DrawMoves(menu, actor, component, context.Owner as ComponentsDriver);
            menu.Separator();
            menu.Item("Open Script", Icon.Code, () =>
            {
                if (script is { } file)
                    ScriptEditor.Open(file.FullPath, file.Line);
            }, enabled: script is not null,
                tooltip: script is { } found ? $"Opens {Path.GetFileName(found.FullPath)} in the script editor"
                    : ScriptLocator.IsProjectType(type) ? $"No script under Assets declares {type.Name}" : "Engine components have no project script");
            menu.Separator();
            menu.Item("Remove Component", Icon.Trash, () => ConfirmRemove(actor, component), enabled: !composed,
                tooltip: composed ? "Composition Actors keep their object's components; edit the object (.xco)" : null);
        }

        private static void DrawMoves(ContextMenu menu, ActorID actor, object component, ComponentsDriver? driver)
        {
            IReadOnlyList<object> components = driver is { Exists: true } && driver.Actor == actor ? driver.Components : Array.Empty<object>();
            int index = -1;
            for (int i = 0; i < components.Count; i++)
                if (ReferenceEquals(components[i], component))
                    index = i;
            bool pinned = components.Count > 0 && ComponentOrder.IsTransform(components[0]);
            int first = ComponentOrderModel.First(pinned);
            int last = components.Count - 1;
            string? blocked = index < 0 ? "Open the actor in the Inspector to reorder" : ComponentOrder.IsTransform(component) ? "Transform stays first"
                : ComponentOrder.BlockedReason(actor) ?? (last - first < 1 ? "No other component to move past" : null);
            void Move(string label, Icon icon, int to, string atEdge)
            {
                bool atLimit = blocked is null && Math.Clamp(to, first, last) == index;
                menu.Item(label, icon, () => driver!.MoveComponent(index, to), enabled: blocked is null && !atLimit, tooltip: blocked ?? (atLimit ? atEdge : null));
            }
            Move("Move to Top", Icon.Sort, first, "Already at the top");
            Move("Move Up", Icon.Sort, index - 1, "Already at the top");
            Move("Move Down", Icon.Sort, index + 1, "Already at the bottom");
            Move("Move to Bottom", Icon.Sort, last, "Already at the bottom");
        }

        public static void ConfirmRemove(ActorID actor, object component)
        {
            Type type = TypeBridge.ToEditor(component.GetType());
            string name = SerializedProperty.Nicify(type.Name);
            string actorName = ActorTree.GetName(actor);
            ComponentIcon icon = ComponentIcons.Get(type);
            ConfirmDialog.Open(new ConfirmRequest
            {
                Title = "Remove Component",
                Message = $"Remove {name} from {actorName}?",
                Detail = PlayMode.IsActive ? "Play mode puts it back at Stop." : "Its field values are lost.",
                DrawPreview = (draw, rect) => icon.Draw(draw, rect.Center, 26.0f),
                Confirm = () =>
                {
                    bool removed = ComponentsDriver.Remove(component);
                    if (removed)
                        Debug.Log($"[Debug] Inspector removed {name} from {actorName}");
                    else
                        Debug.LogWarning($"[Inspector] Could not remove {name} from {actorName}");
                },
            });
        }
    }
}
