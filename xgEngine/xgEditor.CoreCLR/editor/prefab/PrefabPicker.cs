// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Picks a project prefab through the shared ItemPicker (Recent, Favorites, Directory). Prefabs the caller refuses
    // (a loop, too deep) are left out and counted in the hidden note, whose tooltip lists why.
    public sealed class PrefabPicker
    {
        private readonly ItemPicker _picker = new("##prefabs");
        private readonly Source _source = new();
        private readonly string _popupId;

        public PrefabPicker(string popupId) => _popupId = popupId;

        public bool IsOpen => _picker.IsOpen;

        // Opens on the next Draw; blocked gives the reason a prefab can't be picked, or null.
        public void Open(Func<string, string?> blocked, string title)
        {
            _source.Blocked = blocked;
            _source.Title = title;
            _picker.Open(_popupId, false);
        }

        // Draws the popup while open; returns the picked prefab's GUID.
        public string? Draw(Vector2 position)
        {
            _source.Prepare();
            string? key = _picker.DrawPopup(_popupId, position, _source, string.Empty);
            return key is { Length: > 0 } ? key : null;
        }

        private sealed class Source : IPickerSource, ITagSource
        {
            private static readonly IReadOnlyList<PickerTab> _tabs = new[] { PickerTab.Recent, PickerTab.Favorites, PickerTab.Directory };
            private readonly List<PickerItem> _items = new();
            private readonly List<string> _refused = new();

            public Func<string, string?> Blocked { get; set; } = _ => null;
            public string Title { get; set; } = string.Empty;

            public string HistoryKey => "asset:prefab";
            public IReadOnlyList<PickerItem> Items => _items;
            public IReadOnlyList<PickerTab> Tabs => _tabs;
            public ITagSource TagSource => this;
            public float Width => 320.0f;
            public float ListMaxHeight => 300.0f;
            public string SearchHint => "Search prefabs";
            public string LogLabel => "[PrefabPicker] " + Title;

            public void Prepare()
            {
                _items.Clear();
                _refused.Clear();
                if (ProjectService.Assets is not { } assets)
                    return;
                foreach (AssetEntry entry in assets.Index.Entries.Where(e => e.Kind == AssetKind.Prefab))
                {
                    if (assets.GuidOf(entry.RelPath) is not string guid)
                        continue;
                    string? why = Blocked(guid);
                    if (why is not null)
                        _refused.Add($"{AssetNames.DisplayName(entry.RelPath)}: {why}");
                    _items.Add(new PickerItem
                    {
                        Key = guid,
                        Path = entry.RelPath,
                        Name = AssetNames.DisplayName(entry.RelPath),
                        Pickable = why is null,
                        EditorOnly = AssetScope.IsEditorOnly(entry.RelPath),
                    });
                }
            }

            public bool HasTag(PickerItem item, string tag) => ProjectService.Assets?.TagsOf(item.Path).Contains(tag) == true;

            public DrillRow RowOf(PickerItem item, string? sub, bool showSource)
            {
                bool variant = PrefabCache.Get(item.Key)?.Base is { Length: > 0 };
                return new DrillRow(DrillRowKind.Choice, item.Name, Icon.Prefab, variant ? PrefabStyle.Variant : PrefabStyle.Prefab,
                    variant ? "variant" : null, item.Path, Sub: sub, EditorOnly: item.EditorOnly);
            }

            public DrillRow SourceRow(IGrouping<string, PickerItem> source, string label, int count, string current) =>
                new(DrillRowKind.Choice, label, Icon.Folder, Style.Color(StyleColor.IconObject), count.ToString(), "The project's Assets folder", Pick: false, Drill: true);

            public string? HiddenNote(int hidden) => hidden == 1 ? "1 prefab can't go here" : $"{hidden} prefabs can't go here";
            public string? HiddenTooltip => _refused.Count > 0 ? string.Join("\n", _refused.Take(12)) : null;

            public IReadOnlyList<TagCount> UserTags() => Array.Empty<TagCount>();
            public IReadOnlyList<TagCount> AttributeTags() => Array.Empty<TagCount>();
        }
    }
}
