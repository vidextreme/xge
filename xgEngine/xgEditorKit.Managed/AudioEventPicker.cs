// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.imui;
using xg.math;

namespace xg.editor
{
    // One playable audio event as the picker lists it: a clip used as an event, or an event with variations.
    public readonly record struct AudioEventChoice(string Guid, string Id, int VariationCount, string Path, IReadOnlyList<string> Tags, bool IsClash = false)
    {
        public bool HasVariations => VariationCount > 0 || !Path.Contains('.');
    }

    // The editor's audio events for the picker and the AudioEvent field (installed by the editor).
    public interface IAudioEventBrowser
    {
        IReadOnlyList<AudioEventChoice> List();
        AudioEventChoice? Find(string guid);
        // For a clip asset dropped on a field: its own event GUID, or (a variation) the event it belongs to; null = none.
        (string? Guid, string? Why) EventOfClip(string clipPath);
        void Preview(string guid);
    }

    public static class AudioEventBrowser
    {
        public static IAudioEventBrowser? Current { get; set; }
        public static readonly Color32 Color = new(236, 178, 96, 255);
    }

    // An AudioEvent field: shows the event's ID (with variations count), opens the event picker, takes clip drops.
    // Variations aren't listed: a dropped variation sets the event it belongs to.
    public sealed class AudioEventPicker
    {
        private readonly ItemPicker _picker = new("##audioevents");
        private readonly Source _source = new();
        private bool _open;
        private static string? _testOpen = Environment.GetEnvironmentVariable("XG_UI_TEST_EVENT_PICKER");
        private static bool _testOpened;
        private static long _testFirstDrawn;

        public bool Field(string id, string label, ref string guid)
        {
            string popupId = "audio_event_picker##" + id;
            bool changed = false;
            using (Gui.Id(id))
            {
                IAudioEventBrowser? browser = AudioEventBrowser.Current;
                AudioEventChoice? choice = string.IsNullOrEmpty(guid) ? null : browser?.Find(guid);
                string text = string.IsNullOrEmpty(guid) ? "None" : choice?.Id ?? "Missing event";
                string? chip = choice is { HasVariations: true } c ? $"{c.VariationCount} variations" : null;
                Result row = Gui.PickerField(label, text, string.IsNullOrEmpty(guid) ? Icon.None : Icon.Audio, AudioEventBrowser.Color, null, chip, _open);
                Rect rect = Gui.ItemRect;
                if (Drop(browser, rect) is string dropped)
                {
                    changed = dropped != guid;
                    guid = dropped;
                }
                Gui.Tooltip(choice is { } known ? $"{known.Id}\n{known.Path}" : string.IsNullOrEmpty(guid) ? "Click to pick an audio event" : $"No audio event has the GUID {guid}");
                bool test = _testOpen is not null && !_testOpened;
                if (test && _testFirstDrawn == 0)
                    _testFirstDrawn = Environment.TickCount64;
                bool testOpen = test && Environment.TickCount64 - _testFirstDrawn > 1500;
                _testOpened |= testOpen;
                _source.Prepare(browser);
                if ((row & Result.Clicked) != 0 || testOpen)
                {
                    _picker.Open(popupId, false);
                    if (testOpen)
                        _picker.ApplyTest(_source, ItemPicker.HookOptions(_testOpen!.Split(':')));
                }
                string? picked = _picker.DrawPopup(popupId, new Vector2(rect.min.x, rect.max.y), _source, guid);
                _open = _picker.IsOpen;
                if (picked is not null)
                {
                    changed |= picked != guid;
                    guid = picked;
                }
            }
            return changed;
        }

        private static string? Drop(IAudioEventBrowser? browser, Rect rect)
        {
            if (DragPayload.Asset is not { } asset || (!DragPayload.IsDragging && !DragPayload.IsDropping) || browser is null)
                return null;
            bool test = DragPayload.TestTarget == "field";
            Vector2 mouse = Gui.MousePosition;
            if (!test && !(mouse.x >= rect.min.x && mouse.x <= rect.max.x && mouse.y >= rect.min.y && mouse.y <= rect.max.y))
                return null;
            (string? guid, string? why) = Gui.IsDisabled ? (null, "This field is read only") : browser.EventOfClip(asset.Path);
            Gui.Draw.Rect(rect, guid is not null ? new Color32(110, 200, 120, 255) : new Color32(222, 92, 80, 255), 2.0f, 2.0f);
            DragPayload.Hover(rect, why ?? "Set the event", guid is not null);
            if (!DragPayload.IsDropping)
                return null;
            DragPayload.Take();
            Debug.Log($"[Debug] Audio event field drop {asset.DisplayName}: {why ?? "set"}");
            return guid;
        }

        private sealed class Source : IPickerSource, ITagSource
        {
            private static readonly IReadOnlyList<PickerTab> _tabs = new[] { PickerTab.Recent, PickerTab.Favorites, PickerTab.Directory };
            private readonly List<PickerItem> _items = new();
            private readonly Dictionary<string, AudioEventChoice> _choices = new(StringComparer.Ordinal);
            private IAudioEventBrowser? _browser;

            public string HistoryKey => "audioevent";
            public IReadOnlyList<PickerItem> Items => _items;
            public IReadOnlyList<PickerTab> Tabs => _tabs;
            public ITagSource TagSource => this;
            public float Width => 340.0f;
            public float ListMaxHeight => 320.0f;
            public string SearchHint => "Search events, @tag, +tag";
            public string LogLabel => "[EventPicker]";
            public (string Label, Icon Icon)? DirectoryTab => ("By Folder", Icon.Folder);

            public void Prepare(IAudioEventBrowser? browser)
            {
                _browser = browser;
                _items.Clear();
                _choices.Clear();
                if (browser is null)
                    return;
                foreach (AudioEventChoice choice in browser.List())
                {
                    _choices[choice.Guid] = choice;
                    string folder = choice.HasVariations ? "Events" : System.IO.Path.GetDirectoryName(choice.Path)?.Replace('\\', '/') ?? string.Empty;
                    _items.Add(new PickerItem
                    {
                        Key = choice.Guid,
                        Path = folder.Length > 0 ? folder + "/" + choice.Id : choice.Id,
                        Name = choice.Id,
                        Tags = choice.Tags,
                        Pickable = true,
                    });
                }
            }

            public bool HasTag(PickerItem item, string tag)
            {
                if (!_choices.TryGetValue(item.Key, out AudioEventChoice choice))
                    return false;
                return tag switch
                {
                    "@kind:variations" => choice.HasVariations,
                    "@kind:clip" => !choice.HasVariations,
                    _ => choice.Tags.Contains(tag),
                };
            }

            public DrillRow RowOf(PickerItem item, string? sub, bool showSource)
            {
                _choices.TryGetValue(item.Key, out AudioEventChoice choice);
                return new DrillRow(DrillRowKind.Choice, item.Name, choice.HasVariations ? Icon.Stack : Icon.Audio, AudioEventBrowser.Color,
                    choice.HasVariations ? $"{choice.VariationCount} variations" : null, choice.Path, Sub: sub, Tags: choice.Tags);
            }

            public DrillRow SourceRow(IGrouping<string, PickerItem> source, string label, int count, string current) =>
                new(DrillRowKind.Choice, "Project", Icon.Folder, Style.Color(StyleColor.IconObject), count.ToString(), "The project's audio events", Pick: false, Drill: true);

            public void PinnedRows(List<PinnedRow> rows, string current) =>
                rows.Add(new PinnedRow(new DrillRow(DrillRowKind.Choice, "None", Icon.None, default, null, "No event", Current: current.Length == 0), string.Empty));

            public IReadOnlyList<TagCount> UserTags() => _choices.Values.SelectMany(c => c.Tags).Where(t => !t.StartsWith('@'))
                .GroupBy(t => t).Select(g => new TagCount(g.Key, g.Count())).OrderByDescending(t => t.Count).ToList();

            public IReadOnlyList<TagCount> AttributeTags() => new[]
            {
                new TagCount("@kind:clip", _choices.Values.Count(c => !c.HasVariations)),
                new TagCount("@kind:variations", _choices.Values.Count(c => c.HasVariations)),
            };
        }
    }

    // Draws AudioEvent fields as audio event pickers.
    [CustomPropertyDrawer(typeof(AudioEvent))]
    public sealed class AudioEventDrawer : PropertyDrawer
    {
        private readonly AudioEventPicker _picker = new();

        public override void OnGUI(SerializedProperty property, string label)
        {
            AudioEvent value = property.Value is AudioEvent e ? e : default;
            string guid = value.ToString();
            if (_picker.Field(property.Name, label, ref guid))
                property.Value = AudioEvent.FromText(guid);
        }
    }
}
