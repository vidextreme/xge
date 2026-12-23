// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;

namespace xgEditor.CoreCLR
{
    // Names what the editor's context menus act on, for the line at their top. It adds no entries.
    public sealed class ContextMenuTargets : IContextMenuTool
    {
        private const int ListedNames = 8;

        public ToolUsability OnContextMenu(ContextMenuContext context) => ToolUsability.NotApplicable;

        public void OnContextMenuGUI(ContextMenu menu, ContextMenuContext context) { }

        public ContextMenuTarget? OnContextMenuTarget(ContextMenuContext context)
        {
            if (context.Source == ComponentContextMenu.Source && context.Targets is [ActorID owner, { } component, ..])
                return new ContextMenuTarget(ComponentIcons.Get(component.GetType()), SerializedProperty.Nicify(component.GetType().Name), ActorTree.GetName(owner));
            if (context.Source == SceneContextMenu.BackgroundSource)
                return Scene(context.Targets.OfType<EditorScene>().FirstOrDefault());
            if (context.Source == VisibilityContextMenu.GroupSource && context.Targets is [SceneGroup group, EditorScene scene, ..])
                return Several(SceneManager.RefOf(scene, group)) ?? Group(scene, group);
            if (context.Targets.OfType<BuildProfileStore.Entry>().ToList() is { Count: > 0 } profiles)
                return profiles.Count == 1 ? new ContextMenuTarget(Icon.Component, profiles[0].Profile.Name, "Build Profile")
                    : new ContextMenuTarget(Icon.Component, $"{profiles.Count} Build Profiles", Names(profiles.Select(p => p.Profile.Name)));
            foreach (object target in context.Targets)
                if (One(target) is { } known)
                    return known;
            return null;
        }

        private static ContextMenuTarget? One(object target) => target switch
        {
            ActorID actor => Several(actor) ?? Actor(actor),
            AssetRef asset => Asset(asset),
            ScriptModuleInfo module => new ContextMenuTarget(Icon.Component, module.Id, "Module"),
            PipelineFeatureAsset feature => new ContextMenuTarget(Icon.Effects, PipelineEditorView.FeatureLabel(feature), PipelineEditorView.GapName(feature.Gap)),
            RenderFeatureInstanceInfo feature => new ContextMenuTarget(Icon.Effects, feature.Name.Length > 0 ? feature.Name : feature.Key, "Feature from code"),
            RenderGap gap => new ContextMenuTarget(Icon.Effects, PipelineEditorView.GapName(gap), "Pipeline"),
            PrefabFieldTarget field => Field(field.Component, field.Field),
            PrefabEditorFieldTarget field => Field(field.Component, field.Field),
            PrefabEditorComponentTarget component => new ContextMenuTarget(Icon.Component, SerializedProperty.Nicify(PrefabOverridesTab.TypeName(component.Component)), component.Driver.Name),
            PrefabRemovedActor removed => new ContextMenuTarget(Icon.Prefab, "Removed Actor", removed.Instance.Name),
            PrefabOverrideTarget { Override: { Field.Length: > 0 } entry } => Field(entry.Component, entry.Field),
            PrefabOverrideTarget entry => new ContextMenuTarget(Icon.Prefab, "Override", entry.Instance.Name),
            PrefabOverrideGroupTarget group => new ContextMenuTarget(Icon.Prefab, group.Label, $"{group.Overrides.Count} override(s)"),
            _ => null,
        };

        private static ContextMenuTarget Actor(ActorID actor)
        {
            string path = SceneManager.IsMember(actor) ? ActorPlace.Beside(actor).Path : string.Empty;
            int scene = path.IndexOf(" / ", StringComparison.Ordinal);
            ComponentIcon icon = PrefabHierarchy.IconOf(actor) ?? new ComponentIcon(Icon.Actor, null, Style.Color(StyleColor.IconObject));
            return new ContextMenuTarget(icon, ActorTree.GetName(actor), scene < 0 ? path : path[(scene + 3)..]);
        }

        private static ContextMenuTarget Group(EditorScene scene, SceneGroup group)
        {
            string path = ActorPlace.Beside(scene, group).Path;
            int inside = path.IndexOf(" / ", StringComparison.Ordinal);
            return new ContextMenuTarget(Icon.Group, group.Name, inside < 0 ? $"Group in {path}" : $"Group in {path[(inside + 3)..]}", HierarchyStyle.GroupIcon);
        }

        // Empty space acts on the selected group, or on the active scene.
        private static ContextMenuTarget? Scene(EditorScene? clicked)
        {
            if (clicked is null && SceneManager.SelectedGroup is { Group: { } group, Scene: { } owner })
                return Group(owner, group);
            return (clicked ?? SceneManager.Active) is { } scene ? new ContextMenuTarget(Icon.Globe, scene.Name, "Scene") : null;
        }

        private static ContextMenuTarget Asset(AssetRef asset)
        {
            AssetEntry? entry = ProjectService.Assets?.Index.Find(asset.Path);
            bool folder = entry?.IsFolder ?? false;
            int slash = asset.Path.LastIndexOf('/');
            return new ContextMenuTarget(AssetIndex.IconOf(entry?.Kind ?? AssetKind.Other), AssetNames.DisplayName(asset.Path, folder),
                slash > 0 ? asset.Path[..slash].Replace("/", " / ") : folder ? "Folder" : null);
        }

        private static ContextMenuTarget Field(string component, string field) =>
            new(Icon.Prefab, PrefabOverridesTab.FieldName(field), SerializedProperty.Nicify(PrefabOverridesTab.TypeName(component)));

        // The whole selection when the clicked actor or group is part of a larger one, the clicked one named first.
        private static ContextMenuTarget? Several(object clicked)
        {
            object[] items = Selection.Objects.Where(i => i is ActorID or GroupRef).OrderBy(i => !i.Equals(clicked)).ToArray();
            if (items.Length < 2 || !items[0].Equals(clicked))
                return null;
            string kind = items.All(i => i is ActorID) ? "Actors" : items.All(i => i is GroupRef) ? "Groups" : "Items";
            return new ContextMenuTarget(Icon.Stack, $"{items.Length} {kind}",
                Names(items.Select(i => i is ActorID actor ? ActorTree.GetName(actor) : SceneManager.Resolve((GroupRef)i)?.Group.Name ?? "?")));
        }

        private static string Names(IEnumerable<string> names)
        {
            List<string> all = names.ToList();
            return string.Join(", ", all.Take(ListedNames)) + (all.Count > ListedNames ? $" and {all.Count - ListedNames} more" : string.Empty);
        }
    }
}
