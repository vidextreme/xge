// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The Add Component picker: the shared ItemPicker over every component type (ComponentCatalog) with Recent,
    // Favorites, By Directory (Project scripts by folder, Engine by assembly, kits by their folders) and By Namespace.
    // The search takes text (name, type name, folder, namespace) and tags: the user tags of the components' scripts, plus
    // @source:project|engine|kit and @ns:<namespace>. One per Inspector (ComponentsViewState).
    public sealed class ComponentPicker
    {
        public const string PopupId = "inspector_add";
        public const float Width = 420.0f;
        // The key of the fixed first row, for places that also take any actor.
        public const string AnyActor = "$actor";
        private static readonly string? _hook = Environment.GetEnvironmentVariable("XG_UI_TEST_COMPONENT_PICKER");

        private readonly ItemPicker _picker = new("##components");
        private readonly ComponentPickerSource _source = new();

        public bool IsOpen => _picker.IsOpen;

        public void Open(bool anyActor = false)
        {
            _source.AnyActor = anyActor;
            ComponentCatalog.Invalidate();
            _source.Invalidate();
            _picker.Open(PopupId, false);
            if (!string.IsNullOrEmpty(_hook))
            {
                string[] parts = _hook.Split(':');
                Func<string, string?> options = ItemPicker.HookOptions(parts.Skip(1));
                _picker.ApplyTest(_source, name => name == "tab" ? parts[0] : options(name));
            }
        }

        // Draws the popup when open; returns the picked component type.
        public ComponentType? Draw(Vector2 position, IReadOnlyList<object> components)
        {
            _source.Update(components);
            string? key = _picker.DrawPopup(PopupId, position, _source, string.Empty);
            return key is { Length: > 0 } ? ComponentCatalog.Types.FirstOrDefault(t => t.Key == key) : null;
        }

        // Draws the popup when open; returns the picked type's key (AnyActor for the fixed first row).
        public string? DrawKey(Vector2 position, string current)
        {
            _source.Update(Array.Empty<object>());
            return _picker.DrawPopup(PopupId, position, _source, current) is { Length: > 0 } key ? key : null;
        }

        private sealed class ComponentPickerSource : IPickerSource, ITagSource
        {
            private static readonly IReadOnlyList<PickerTab> _tabs = new[] { PickerTab.Recent, PickerTab.Favorites, PickerTab.Directory, PickerTab.Namespace };
            private readonly HashSet<string> _onActor = new(StringComparer.Ordinal);
            private List<PickerItem> _items = new();
            private readonly List<TagCount> _userTags = new();
            private readonly List<TagCount> _attributeTags = new();
            private IReadOnlyList<ComponentType>? _builtFrom;
            private int _indexVersion = -1;
            private int _kitVersion = -1;
            private bool _hideTransform;

            public bool AnyActor { get; set; }

            public void PinnedRows(List<PinnedRow> rows, string current)
            {
                if (AnyActor)
                    rows.Add(new PinnedRow(new DrillRow(DrillRowKind.Choice, "Actor", Icon.Actor, Style.Color(StyleColor.IconObject), null, "Any actor",
                        Current: current.Length == 0), ComponentPicker.AnyActor));
            }

            public string HistoryKey => "component";
            public IReadOnlyList<PickerItem> Items => _items;
            public IReadOnlyList<PickerTab> Tabs => _tabs;
            public ITagSource TagSource => this;
            public float Width => ComponentPicker.Width;
            public float ListMaxHeight => 320.0f;
            public string SearchHint => "Search components, @tag, +tag";
            public string LogLabel => "[ComponentPicker]";

            public void Invalidate() => _builtFrom = null;

            public void Update(IReadOnlyList<object> components)
            {
                _onActor.Clear();
                bool hasTransform = false;
                foreach (object component in components)
                {
                    _onActor.Add(TypeBridge.KeyOf(component.GetType()));
                    hasTransform |= ComponentOrder.IsTransform(component);
                }
                int indexVersion = ProjectService.Assets?.Index.Version ?? 0;
                IReadOnlyList<ComponentType> types = ComponentCatalog.Types;
                if (ReferenceEquals(types, _builtFrom) && indexVersion == _indexVersion && KitService.Version == _kitVersion && hasTransform == _hideTransform)
                    return;
                _builtFrom = types;
                _indexVersion = indexVersion;
                _kitVersion = KitService.Version;
                _hideTransform = hasTransform;
                Build(types);
            }

            private void Build(IReadOnlyList<ComponentType> types)
            {
                List<PickerItem> items = new();
                AssetTags? tags = ProjectService.Assets?.Tags;
                Dictionary<string, int> userCounts = new(StringComparer.OrdinalIgnoreCase);
                Dictionary<string, int> attributeCounts = new(StringComparer.OrdinalIgnoreCase);
                foreach (ComponentType type in types)
                {
                    if (_hideTransform && type.Type == typeof(Transform))
                        continue;
                    ScriptLocator.ScriptFile? script = ScriptLocator.Find(type.Type);
                    string scriptPath = script is { RelPath.Length: > 0 } file ? file.RelPath : string.Empty;
                    string typeName = type.Type.Name;
                    string sourceKey, sourceLabel, path;
                    int order, depth;
                    if (ScriptLocator.IsProjectType(type.Type))
                    {
                        (sourceKey, sourceLabel, order, depth) = ("project", "Project", 0, 1);
                        path = scriptPath.Length > 0 ? PickerModel.FolderOf(scriptPath) + "/" + typeName : "Assets/" + typeName;
                    }
                    else if (ScriptLocator.KitOf(type.Type) is { } kit)
                    {
                        (sourceKey, sourceLabel, order) = ("kit:" + kit.Id, kit.Name, 2);
                        depth = kit.RelRoot.Split('/').Length;
                        path = scriptPath.Length > 0 ? PickerModel.FolderOf(scriptPath) + "/" + typeName : kit.RelRoot + "/" + typeName;
                    }
                    else
                    {
                        (sourceKey, sourceLabel, order, depth) = ("engine", "Engine", 1, 1);
                        path = $"Engine/{type.Type.Assembly.GetName().Name}/{typeName}";
                    }
                    IReadOnlyList<string> userTags = scriptPath.Length > 0 && tags is not null ? tags.Get(scriptPath) : Array.Empty<string>();
                    foreach (string tag in userTags)
                        userCounts[tag] = userCounts.TryGetValue(tag, out int n) ? n + 1 : 1;
                    string source = "@source:" + sourceKey.Split(':')[0];
                    attributeCounts[source] = attributeCounts.TryGetValue(source, out int s) ? s + 1 : 1;
                    if (type.Type.Namespace is { Length: > 0 } ns)
                        attributeCounts["@ns:" + ns] = attributeCounts.TryGetValue("@ns:" + ns, out int c) ? c + 1 : 1;
                    items.Add(new PickerItem
                    {
                        Key = type.Key,
                        Path = path,
                        Name = type.Name,
                        Namespace = type.Type.Namespace,
                        SourceKey = sourceKey,
                        SourceLabel = sourceLabel,
                        SourceOrder = order,
                        RootDepth = depth,
                        Tags = userTags,
                        Data = type,
                    });
                }
                _items = items;
                _userTags.Clear();
                _userTags.AddRange(userCounts.OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase).Select(p => new TagCount(p.Key, p.Value)));
                _attributeTags.Clear();
                _attributeTags.AddRange(attributeCounts.OrderBy(p => p.Key.StartsWith("@ns:") ? 1 : 0).ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase).Select(p => new TagCount(p.Key, p.Value)));
            }

            public bool HasTag(PickerItem item, string tag)
            {
                if (!tag.StartsWith('@'))
                    return item.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase);
                int colon = tag.IndexOf(':');
                if (colon < 0)
                    return false;
                string value = tag[(colon + 1)..];
                return tag[1..colon] switch
                {
                    "source" => string.Equals(item.SourceKey.Split(':')[0], value, StringComparison.OrdinalIgnoreCase) || string.Equals(item.SourceKey, value, StringComparison.OrdinalIgnoreCase),
                    "ns" => item.Namespace is { } ns && (string.Equals(ns, value, StringComparison.OrdinalIgnoreCase) || ns.StartsWith(value + ".", StringComparison.OrdinalIgnoreCase)),
                    "type" => string.Equals(value, "component", StringComparison.OrdinalIgnoreCase),
                    _ => false,
                };
            }

            public DrillRow RowOf(PickerItem item, string? sub, bool showSource)
            {
                Type type = item.Data is ComponentType component ? component.Type : typeof(object);
                ComponentIcon icon = ComponentIcons.Get(type);
                string ns = string.IsNullOrEmpty(item.Namespace) ? PickerModel.GlobalNamespace : item.Namespace;
                bool onActor = _onActor.Contains(item.Key);
                return new DrillRow(DrillRowKind.Choice, item.Name, icon.Icon, icon.Color,
                    onActor ? "on actor" : showSource ? item.SourceLabel : null, $"{type.FullName}\n{item.Path}",
                    TwoLine: true, Sub: sub is { Length: > 0 } ? $"{ns} · {sub}" : ns, Tags: item.Tags.Count > 0 ? item.Tags : null,
                    DrawIcon: (draw, center, size) => icon.Draw(draw, center, size));
            }

            public DrillRow SourceRow(IGrouping<string, PickerItem> source, string label, int count, string current)
            {
                string key = source.Key.Split(':')[0];
                (Icon icon, Color32 color, string tip) = key switch
                {
                    "engine" => (Icon.Data, Style.Color(StyleColor.Icon), "Components of the engine's assemblies"),
                    "kit" => (Icon.Puzzle, Style.Color(StyleColor.IconObject), $"Components of the kit {source.First().SourceLabel}"),
                    _ => (Icon.Folder, Style.Color(StyleColor.IconObject), "The project's components, by script folder"),
                };
                return new DrillRow(DrillRowKind.Choice, label, icon, color, count.ToString(), tip, Pick: false, Drill: true);
            }

            public IReadOnlyList<TagCount> UserTags() => _userTags;

            public IReadOnlyList<TagCount> AttributeTags() => _attributeTags;

            public Icon IconOf(string tag) => tag.StartsWith("@source:") ? Icon.Folder : tag.StartsWith("@ns:") ? Icon.Code : Icon.Tag;
        }
    }
}
