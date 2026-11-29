// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using xg.imui;
using xg.math;

namespace xg.editor
{
    // One asset offered by a picker: its GUID (32 hex digits), project-relative path and display name.
    public readonly record struct AssetChoice(string Guid, string Path, string Name);

    // The project's assets as pickers see them. The editor sets AssetBrowser.Current when a project opens.
    public interface IAssetBrowser
    {
        // Project-relative path of an asset GUID, or null when no asset has it.
        string? PathOf(string guid);
        // Assets of a Navigator kind ("mesh", "material", "image", "shader"), sorted by path.
        IReadOnlyList<AssetChoice> List(string kind);
        // The GUID of the last selected asset of that kind, or null.
        string? SelectedGuid(string kind);
        // Icon of a kind.
        Icon IconOf(string kind);
        // Colour of a kind's icon.
        Color32 IconColorOf(string kind) => Style.Color(StyleColor.Icon);
        // A thumbnail of the asset, or null (the field shows the kind icon).
        Texture? ThumbnailOf(string guid) => null;
        // Built-in engine assets of a kind, listed in their own section after None.
        IReadOnlyList<AssetChoice> ListBuiltIn(string kind) => EngineAssets.List(kind);
    }

    public static class AssetBrowser
    {
        public static IAssetBrowser? Current { get; set; }

        public static string NameOf(string? guid)
        {
            if (string.IsNullOrEmpty(guid))
                return "None";
            string? path = Current?.PathOf(guid) ?? EngineAssets.PathOf(guid);
            return path is null ? $"Missing ({guid[..Math.Min(8, guid.Length)]})" : AssetNames.DisplayName(path);
        }
    }

    // An asset field: the value column shows the asset's name (click to pick), the popup lists the project's assets of
    // one kind with a search field, None and "Use selected". One instance per drawn field (it keeps the search text).
    public sealed class AssetPicker
    {
        private const float PopupWidth = 260.0f;
        private const float RowHeight = 22.0f;
        private const float ListMaxHeight = 220.0f;

        private readonly TextBuffer _search = new(64);
        private readonly List<(AssetChoice Choice, string? Header)> _filtered = new();
        private Vector2 _popupPosition;
        private bool _open;
        private static readonly string? _testOpen = Environment.GetEnvironmentVariable("XG_UI_TEST_ASSET_PICKER");

        // Extra choices listed first under ExtraHeader (the Model Editor's FBX materials not extracted yet). Their Guid is
        // a token the owner understands (PendingPrefix + name); while the value is one, the field shows its name in amber
        // with ExtraChip.
        public IReadOnlyList<AssetChoice>? Extra { get; set; }
        public string ExtraHeader { get; set; } = "From this file";
        public string ExtraChip { get; set; } = "not extracted";
        public const string PendingPrefix = "fbx:";
        private static long _testFirstDrawn;
        private static bool _testOpened;

        // guid: 32 hex digits, or empty for none. Returns true when the user picked another asset.
        // chip: optional dim text inside the field (a texture slot's usage).
        public bool Field(string id, string label, string kind, ref string guid, string? chip = null)
        {
            string popupId = "asset_picker##" + id;
            bool changed = false;
            using (Gui.Id(id))
            {
                IAssetBrowser? browser = AssetBrowser.Current;
                bool pending = guid.StartsWith(PendingPrefix, StringComparison.Ordinal);
                bool empty = string.IsNullOrEmpty(guid);
                Icon icon = empty ? Icon.None : pending ? Icon.File : browser?.IconOf(kind) ?? Icon.File;
                Color32 pendingColor = new(240, 196, 106, 255);
                Color32 iconColor = pending ? pendingColor : browser?.IconColorOf(kind) ?? Style.Color(StyleColor.Icon);
                Texture? thumbnail = empty || pending ? null : browser?.ThumbnailOf(guid);
                string text = pending ? guid[PendingPrefix.Length..] : AssetBrowser.NameOf(guid);
                Result row = Gui.PickerField(label, text, icon, iconColor, thumbnail, pending ? ExtraChip : chip, _open);
                if (pending)
                {
                    Gui.Draw.Rect(Gui.ItemRect, pendingColor, 2.0f, 1.0f);
                }
                string? path = empty || pending ? null : AssetBrowser.Current?.PathOf(guid) ?? EngineAssets.PathOf(guid);
                Gui.Tooltip(pending ? $"{text} from this file isn't extracted yet; it's assigned once it is" :
                    path ?? (empty ? $"Click to pick a {kind}" : $"No asset has the GUID {guid}"));
                bool testField = !string.IsNullOrEmpty(_testOpen) && !_testOpened && (_testOpen == "1" || _testOpen == kind);
                if (testField && _testFirstDrawn == 0)
                    _testFirstDrawn = Environment.TickCount64;
                bool testOpen = testField && Environment.TickCount64 - _testFirstDrawn > 1500;
                _testOpened |= testOpen;
                if ((row & Result.Clicked) != 0 || testOpen)
                {
                    Rect item = Gui.ItemRect;
                    _popupPosition = new Vector2(MathF.Max(item.max.x - PopupWidth, item.min.x), item.max.y + 2.0f);
                    _search.Text = string.Empty;
                    Gui.OpenPopup(popupId);
                }
                changed = DrawPopup(popupId, kind, ref guid);
            }
            return changed;
        }

        private bool DrawPopup(string popupId, string kind, ref string guid)
        {
            using var popup = Gui.Popup(popupId, _popupPosition, new Vector2(PopupWidth, 0.0f));
            _open = popup.IsOpen;
            if (!popup.IsOpen)
                return false;
            IAssetBrowser? browser = AssetBrowser.Current;
            bool changed = false;
            Gui.Space(4.0f);
            using (Gui.Horizontal())
            {
                Gui.Space(2.0f);
                Gui.SearchField("##asset_search", _search, 0.0f);
                string? selected = browser?.SelectedGuid(kind);
                if (selected is not null && Gui.Button("Use selected"))
                {
                    changed = selected != guid;
                    guid = selected;
                    Gui.ClosePopup();
                }
                Gui.Space(2.0f);
            }

            string filter = _search.Text.Trim();
            _filtered.Clear();
            if (Extra is { Count: > 0 } extra)
                AddSection(ExtraHeader, extra, filter);
            _filtered.Add((new AssetChoice(string.Empty, string.Empty, "None"), null));
            IReadOnlyList<AssetChoice> builtIn = browser?.ListBuiltIn(kind) ?? EngineAssets.List(kind);
            AddSection("Built-in", builtIn, filter);
            if (browser is not null)
                AddSection("Project", browser.List(kind), filter);

            float listHeight = _filtered.Count * (RowHeight + 2.0f) + 4.0f;
            using var list = Gui.ScrollArea("##asset_list", new Vector2(PopupWidth, MathF.Min(listHeight, ListMaxHeight)));
            if (!list.IsOpen)
                return changed;
            float width = MathF.Max(Gui.AvailableSize.x, 1.0f);
            using var canvas = Gui.Canvas("##asset_items", new Vector2(width, listHeight));
            Painter draw = canvas.Draw;
            Icon icon = browser?.IconOf(kind) ?? Icon.File;
            for (int i = 0; i < _filtered.Count; i++)
            {
                (AssetChoice choice, string? header) = _filtered[i];
                Rect row = Rect.FromXYWH(4.0f, 2.0f + i * (RowHeight + 2.0f), width - 8.0f, RowHeight);
                if (header is not null)
                {
                    using (Gui.Font(FontStyle.Bold))
                        draw.Text(new Vector2(row.min.x + 4.0f, MathF.Round(row.min.y + row.Height - Gui.MeasureText(header).y - 2.0f)), Style.Color(StyleColor.TextDim), header);
                    continue;
                }
                Result hit;
                using (Gui.Id(i))
                    hit = Gui.HitArea("##asset_item", row);
                if (choice.Path.Length > 0)
                    Gui.Tooltip(choice.Path);
                bool current = choice.Guid == guid;
                Color32 fill = Style.Color(current ? StyleColor.Accent : hit.Hovered() ? StyleColor.ButtonHover : StyleColor.Button);
                draw.RectFilled(row, fill, 3.0f);
                Color32 text = Style.Color(current ? StyleColor.TextOnAccent : StyleColor.Text);
                float cy = row.min.y + row.Height * 0.5f;
                if (choice.Path.Length > 0)
                    draw.Icon(icon, new Vector2(row.min.x + 12.0f, cy), 12.0f, text);
                draw.Text(new Vector2(row.min.x + 24.0f, MathF.Round(cy - Gui.MeasureText(choice.Name).y * 0.5f)), text, choice.Name);
                if (hit.Clicked())
                {
                    changed = choice.Guid != guid;
                    guid = choice.Guid;
                    Gui.ClosePopup();
                }
            }
            return changed;
        }

        // A section header and the choices matching the filter; nothing when none match.
        private void AddSection(string header, IReadOnlyList<AssetChoice> choices, string filter)
        {
            bool first = true;
            foreach (AssetChoice choice in choices)
            {
                if (filter.Length > 0 && !choice.Path.Contains(filter, StringComparison.OrdinalIgnoreCase) && !choice.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (first)
                    _filtered.Add((default, header));
                first = false;
                _filtered.Add((choice, null));
            }
        }
    }

    // Draws AssetReference fields as asset pickers; [AssetType("mesh")] on the field picks the kind (default any file).
    [CustomPropertyDrawer(typeof(AssetReference))]
    public sealed class AssetReferenceDrawer : PropertyDrawer
    {
        private readonly AssetPicker _picker = new();

        public override void OnGUI(SerializedProperty property, string label)
        {
            AssetReference value = property.Value is AssetReference reference ? reference : default;
            string kind = FieldInfo?.GetCustomAttribute<AssetTypeAttribute>()?.Kind ?? "other";
            string guid = value.ToString();
            if (_picker.Field(property.Name, label, kind, ref guid))
                property.Value = AssetReference.FromText(guid);
        }
    }
}
