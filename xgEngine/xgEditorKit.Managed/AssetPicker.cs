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
        // Assets of a Navigator kind ("mesh", "material", "image", "shader"; "texture" = images and render textures),
        // sorted by path.
        IReadOnlyList<AssetChoice> List(string kind);
        // The GUID of the last selected asset of that kind, or null.
        string? SelectedGuid(string kind);
        // Icon of a kind.
        Icon IconOf(string kind);
        // Colour of a kind's icon.
        Color32 IconColorOf(string kind) => Style.Color(StyleColor.Icon);
        // A thumbnail of the asset, or null (the field shows the kind icon).
        Texture? ThumbnailOf(string guid) => null;
        // Whether assets of a kind have thumbnails: their fields and drop-down rows are larger to show them.
        bool HasThumbnails(string kind) => kind is "material" or "archetype" or "mesh" or "image" or "texture";
        // Built-in engine assets of a kind, listed in their own section after None.
        IReadOnlyList<AssetChoice> ListBuiltIn(string kind) => EngineAssets.List(kind);
        // The cooked collision of a model (project or built-in), or null when it has none.
        CollisionAssets.Summary? CollisionOf(string guid) => null;
        // The cooked collision items of a model without the combined item: meshes ("Body") and, for meshes with several
        // submeshes, submeshes ("Body/helmet"), with their item GUIDs and summaries, in file order.
        IReadOnlyList<(string Mesh, string ItemGuid, CollisionAssets.Summary Summary)> CollisionItemsOf(string guid) =>
            Array.Empty<(string, string, CollisionAssets.Summary)>();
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
        // Thumbnail sizes of fields (kinds with thumbnails), compact fields (submesh table rows) and drop-down rows.
        public const float FieldThumbnail = 40.0f;
        public const float CompactThumbnail = 32.0f;
        private const float RowThumbnail = 48.0f;
        private const float PopupWidth = 260.0f;
        private const float LargePopupWidth = 340.0f;
        private const float RowHeight = 22.0f;
        private const float LargeRowHeight = 56.0f;
        private const float RowGap = 2.0f;
        private const float ListMaxHeight = 220.0f;
        private const float LargeListMaxHeight = 400.0f;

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

        // Which assets of the kind the popup offers (built-in and project sections, and "Use selected"); null offers all.
        public Func<AssetChoice, bool>? Filter { get; set; }

        // The field's thumbnail size for kinds with thumbnails.
        public float ThumbnailSize { get; set; } = FieldThumbnail;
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
                bool large = browser?.HasThumbnails(kind) ?? false;
                Result row = Gui.PickerField(label, text, icon, iconColor, thumbnail, pending ? ExtraChip : chip, _open, large ? ThumbnailSize : 14.0f);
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
                    _popupPosition = new Vector2(MathF.Max(item.max.x - (large ? LargePopupWidth : PopupWidth), item.min.x), item.max.y + 2.0f);
                    _search.Text = string.Empty;
                    Gui.OpenPopup(popupId);
                }
                changed = DrawPopup(popupId, kind, ref guid);
            }
            return changed;
        }

        private bool DrawPopup(string popupId, string kind, ref string guid)
        {
            IAssetBrowser? browser = AssetBrowser.Current;
            bool large = browser?.HasThumbnails(kind) ?? false;
            float popupWidth = large ? LargePopupWidth : PopupWidth;
            using var popup = Gui.Popup(popupId, _popupPosition, new Vector2(popupWidth, 0.0f));
            _open = popup.IsOpen;
            if (!popup.IsOpen)
                return false;
            bool changed = false;
            Gui.Space(4.0f);
            using (Gui.Horizontal())
            {
                Gui.Space(2.0f);
                Gui.SearchField("##asset_search", _search, 0.0f);
                string? selected = browser?.SelectedGuid(kind);
                if (selected is not null && Filter is { } accept && !accept(new AssetChoice(selected, browser!.PathOf(selected) ?? string.Empty, string.Empty)))
                    selected = null;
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

            float listHeight = 4.0f;
            for (int i = 0; i < _filtered.Count; i++)
                listHeight += HeightOf(i, large) + RowGap;
            using var list = Gui.ScrollArea("##asset_list", new Vector2(popupWidth, MathF.Min(listHeight, large ? LargeListMaxHeight : ListMaxHeight)));
            if (!list.IsOpen)
                return changed;
            float width = MathF.Max(Gui.AvailableSize.x, 1.0f);
            using var canvas = Gui.Canvas("##asset_items", new Vector2(width, listHeight));
            Painter draw = canvas.Draw;
            Icon icon = browser?.IconOf(kind) ?? Icon.File;
            Color32 kindColor = browser?.IconColorOf(kind) ?? Style.Color(StyleColor.Icon);
            float y = 2.0f;
            int stripe = 0;
            for (int i = 0; i < _filtered.Count; i++)
            {
                (AssetChoice choice, string? header) = _filtered[i];
                Rect row = Rect.FromXYWH(4.0f, y, width - 8.0f, HeightOf(i, large));
                y += row.Height + RowGap;
                stripe = header is not null ? 0 : stripe + 1;
                if (!Gui.IsVisible(row))
                    continue;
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
                if (large && choice.Path.Length > 0)
                    DrawLargeRow(draw, row, choice, choice.Guid.StartsWith(PendingPrefix, StringComparison.Ordinal) ? null : browser?.ThumbnailOf(choice.Guid),
                        icon, kindColor, text, current, stripe % 2 == 0 && !current && !hit.Hovered());
                else if (choice.Path.Length > 0)
                    draw.Icon(icon, new Vector2(row.min.x + 12.0f, cy), 12.0f, text);
                if (!large || choice.Path.Length == 0)
                    draw.Text(new Vector2(row.min.x + (choice.Path.Length > 0 ? 24.0f : 8.0f), MathF.Round(cy - Gui.MeasureText(choice.Name).y * 0.5f)), text, choice.Name);
                if (hit.Clicked())
                {
                    changed = choice.Guid != guid;
                    guid = choice.Guid;
                    Gui.ClosePopup();
                }
            }
            return changed;
        }

        // Headers and None stay one line tall.
        private float HeightOf(int index, bool large) =>
            large && _filtered[index].Header is null && _filtered[index].Choice.Path.Length > 0 ? LargeRowHeight : RowHeight;

        // A row of a kind with thumbnails: the thumbnail (or the kind icon), the name and its folder under it.
        private static void DrawLargeRow(Painter draw, Rect row, AssetChoice choice, Texture? thumbnail, Icon icon, Color32 iconColor, Color32 text, bool current, bool stripe)
        {
            if (stripe)
                draw.RectFilled(row, new Color32(255, 255, 255, 10), 3.0f);
            Rect box = Rect.FromXYWH(row.min.x + 4.0f, row.min.y + (row.Height - RowThumbnail) * 0.5f, RowThumbnail, RowThumbnail);
            draw.RectFilled(box, new Color32(0, 0, 0, 70), 2.0f);
            if (thumbnail is not null)
            {
                float scale = RowThumbnail / Math.Max(Math.Max(thumbnail.Width, thumbnail.Height), 1);
                draw.Image(thumbnail, Rect.FromCenterSize(box.Center, new Vector2(thumbnail.Width * scale, thumbnail.Height * scale)));
            }
            else
                draw.Icon(icon, box.Center, 32.0f, iconColor);
            float x = box.max.x + 10.0f;
            float line = Gui.MeasureText("A").y;
            string name = Fit(choice.Name, row.max.x - x - 4.0f);
            int slash = choice.Path.LastIndexOf('/');
            if (slash <= 0)
            {
                draw.Text(new Vector2(x, MathF.Round(row.Center.y - line * 0.5f)), text, name);
                return;
            }
            draw.Text(new Vector2(x, MathF.Round(row.Center.y - line - 1.0f)), text, name);
            draw.Text(new Vector2(x, MathF.Round(row.Center.y + 2.0f)), current ? text : Style.Color(StyleColor.TextDim), Fit(choice.Path[..slash], row.max.x - x - 4.0f));
        }

        private static string Fit(string text, float width)
        {
            if (Gui.MeasureText(text).x <= width)
                return text;
            for (int length = text.Length - 1; length > 0; length--)
                if (Gui.MeasureText(text[..length] + "...").x <= width)
                    return text[..length] + "...";
            return string.Empty;
        }

        // A section header and the choices matching the filter; nothing when none match.
        private void AddSection(string header, IReadOnlyList<AssetChoice> choices, string filter)
        {
            bool first = true;
            foreach (AssetChoice choice in choices)
            {
                if (Filter is { } accept && !accept(choice))
                    continue;
                if (filter.Length > 0 &&!choice.Path.Contains(filter, StringComparison.OrdinalIgnoreCase) && !choice.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (first)
                    _filtered.Add((default, header));
                first = false;
                _filtered.Add((choice, null));
            }
        }
    }

    // [CollisionMesh] on a model AssetReference: lists only models whose cooked collision has what the sibling mode field
    // (a ColliderMeshMode: 0 = convex hull, 1 = triangle mesh) needs, and says so when the chosen model lacks it.
    [CustomPropertyDrawer(typeof(CollisionMeshAttribute))]
    public sealed class CollisionMeshDrawer : PropertyDrawer
    {
        private readonly CollisionMeshPicker _picker = new();

        public override void OnGUI(SerializedProperty property, string label)
        {
            CollisionMeshAttribute attribute = Attribute as CollisionMeshAttribute ?? new CollisionMeshAttribute();
            bool triangles = property.Sibling(attribute.ModeField) is { } mode && System.Convert.ToInt32(mode.Value) == 1;
            SerializedProperty? itemField = attribute.ItemField.Length > 0 ? property.Sibling(attribute.ItemField) : null;
            IAssetBrowser? browser = AssetBrowser.Current;
            AssetReference value = property.Value is AssetReference reference ? reference : default;
            string guid = value.IsNone ? string.Empty : value.ToString();
            ResourceGUID itemValue = itemField?.Value is ResourceGUID current ? current : default;
            string item = itemValue.IsZero ? string.Empty : itemValue.ToString();
            _picker.Triangles = triangles;
            if (_picker.Field(property.Name, label, ref guid, ref item))
            {
                property.Value = AssetReference.FromText(guid);
                if (itemField is not null)
                    itemField.Value = ParseGuid(item);
            }
            if (guid.Length == 0 || browser is null)
                return;
            CollisionAssets.Summary? picked = item.Length == 0 ? browser.CollisionOf(guid)
                : browser.CollisionItemsOf(guid).FirstOrDefault(i => string.Equals(i.ItemGuid, item, StringComparison.OrdinalIgnoreCase)) is { ItemGuid: not null } found ? found.Summary : null;
            if (picked is not { } s || (triangles ? !s.HasMesh : !s.HasHull))
                Gui.PropertyLabel(" ", picked is null && item.Length > 0 ? "That mesh has no collision any more: pick another"
                    : triangles ? "No triangle mesh here: set its Collision to Convex Hull and Triangle Mesh" : "No collision: set its Collision to Convex Hull");
        }

        public static ResourceGUID ParseGuid(string text) =>
            text.Length == 32 && ulong.TryParse(text[..16], System.Globalization.NumberStyles.HexNumber, null, out ulong hi) &&
            ulong.TryParse(text[16..], System.Globalization.NumberStyles.HexNumber, null, out ulong lo) ? new ResourceGUID(hi, lo) : default;
    }

    // The collision item is picked through the [CollisionMesh] field's drill-down, so its own row draws nothing.
    [CustomPropertyDrawer(typeof(CollisionItemAttribute))]
    public sealed class CollisionItemDrawer : PropertyDrawer
    {
        public override void OnGUI(SerializedProperty property, string label)
        {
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
            string kind = (FieldInfo is null ? null : TypeBridge.GetAttributeData(FieldInfo, typeof(AssetTypeAttribute)))?.ConstructorArguments
                .FirstOrDefault().Value as string ?? "other";
            string guid = value.ToString();
            if (_picker.Field(property.Name, label, kind, ref guid))
                property.Value = AssetReference.FromText(guid);
        }
    }
}
