// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.imui;
using xg.math;

namespace xg.editor
{
    public enum TagFieldMode
    {
        // A tag filter (TagQuery): "+" chips, "@" attribute chips and the match tooltip.
        Query,
        // A list of tags edited in place (an asset's or an item's user tags), with read-only import tags on demand.
        Asset,
        // A search: free text plus chips. "@tag" adds a must-have chip (AND), "+tag" an any-of chip (OR), and
        // "@group:value" an attribute chip; any other text is the search text.
        Search,
    }

    // The tags a TagField suggests and how they look.
    public interface ITagSource
    {
        // User tags with the number of entries carrying each, most used first.
        IReadOnlyList<TagCount> UserTags();
        // Attribute tags ("@type:mesh", "@ext:png", "@source:project") with their counts.
        IReadOnlyList<TagCount> AttributeTags();
        Icon IconOf(string tag) => tag.StartsWith("@ext:") ? Icon.File : Icon.Tag;
        Color32 ColorOf(string tag) => tag.StartsWith('@') ? Style.Color(StyleColor.Icon) : Style.Color(StyleColor.IconComponent);
    }

    // The standard tag control: chips that wrap, plus an autocomplete field. Enter, Tab or a clicked suggestion adds a
    // chip, the chip's x removes it, and Backspace in the empty field removes the last one.
    //
    // Query mode: plain chips (Accent) must all match, "+" chips (teal) match on their own, and "@group:value" chips are
    // attribute tags (@type, @ext and import tags such as @texture:bc1). Typing "@" completes attribute tags, other text
    // completes user tags, and hovering the chips shows the match logic.
    //
    // Asset mode: the chips are the tags of one asset or item. A toggle at the end of the field shows its read-only
    // import tags first, without an x.
    //
    // Search mode: the field keeps free text (SearchText); a word starting with "@" or "+" completes tags and becomes a
    // chip, and the rest of the text stays. Suggestions draw inline under the field.
    public sealed class TagField
    {
        private const float ChipHeight = 18.0f;
        private const float ChipGap = 4.0f;
        private const float RowGap = 4.0f;
        private const float MinFieldWidth = 90.0f;
        private const float ToggleWidth = 26.0f;
        private const int InlineRows = 8;
        private static readonly Color32 _orColor = new(47, 125, 114, 255);
        private static readonly Color32 _orText = new(226, 245, 241, 255);

        private readonly AutoCompleteField _field;
        private ITagSource? _source;
        private IReadOnlyCollection<string>? _used;
        private string? _pendingType;
        private int _pendingTypeFrames;

        public TagField(string id, TagFieldMode mode = TagFieldMode.Query)
        {
            Mode = mode;
            _field = new AutoCompleteField(id + "_field", 256) { Inline = mode == TagFieldMode.Search };
            _field.Source = Suggest;
        }

        public TagFieldMode Mode { get; }

        // Query and Search modes: the current chips.
        public TagQuery Query { get; private set; } = new();

        // Search mode: the typed text outside the tag word being typed.
        public string SearchText => FreeText(_field.Text.Text);

        // Search mode: no chips and no text.
        public bool IsEmpty => Query.IsEmpty && SearchText.Length == 0;

        // Asset mode: shows the read-only import tags before the user tags.
        public bool ShowImportTags { get; set; }

        public bool Active => _field.Active;

        public void SetQuery(string text) => Query = TagQuery.Parse(text);

        public void Focus() => _field.Focus();

        public void Reset(bool focus) => _field.SetText(string.Empty, focus);

        // Search mode: clears the chips and the text.
        public void Clear(bool focus)
        {
            Query = new TagQuery();
            _field.SetText(string.Empty, focus);
        }

        // Types text into the field and opens its suggestions once the field has been on screen for delayFrames frames
        // (test hook).
        public void Type(string text, int delayFrames = 0)
        {
            _pendingType = text;
            _pendingTypeFrames = delayFrames;
        }

        public void AddChip(string tag, bool or)
        {
            tag = TagQuery.Normalize(tag);
            if (tag.Length > 0 && !Query.Chips.Any(c => c.Tag == tag))
                Query.Chips.Add(new TagChip(tag, or));
        }

        // Query mode. Returns true when the chips changed.
        public bool OnGUI(ITagSource source, string matchSummary)
        {
            _source = source;
            _used = Query.Chips.Select(c => c.Tag).ToHashSet();
            string tooltip = Query.IsEmpty ? "Type a tag; +tag adds an OR tag, @ shows type, extension and import tags" : Query.Describe() + "\n" + matchSummary;
            string? hint = Query.IsEmpty ? "Add tag (+tag = or, @ = type)" : null;
            Edit edit = Draw(Query.Chips, tooltip, hint, false);
            return ApplyQueryEdit(edit, TagQuery.Normalize(edit.Commit?.TrimStart('+') ?? string.Empty));
        }

        // Search mode. Returns true when the chips or the search text changed.
        public bool OnSearchGUI(ITagSource source, string? hint = null)
        {
            _source = source;
            _used = Query.Chips.Select(c => c.Tag).ToHashSet();
            string before = SearchText;
            string tooltip = "Type to search names and folders. @tag must have the tag, +tag may have it, @type: @ext: @source: are attributes";
            Edit edit = Draw(Query.Chips, Query.IsEmpty ? tooltip : Query.Logic(SearchText), Query.IsEmpty && before.Length == 0 ? hint ?? "Search, @tag, +tag" : null, false);
            bool changed = false;
            if (edit.Commit is not null)
            {
                string token = edit.Commit.Trim();
                if (token.StartsWith('@') || token.StartsWith('+'))
                {
                    bool or = token.StartsWith('+');
                    string tag = token.TrimStart('+');
                    tag = tag.StartsWith('@') && !tag.Contains(':') ? tag[1..] : tag;
                    tag = TagQuery.Normalize(tag);
                    if (tag.Length > 0 && !Query.Chips.Any(c => c.Tag == tag))
                    {
                        Query.Chips.Add(new TagChip(tag, or));
                        changed = true;
                    }
                }
            }
            else if (edit.BackspaceOnEmpty && Query.Chips.Count > 0)
            {
                Query.Chips.RemoveAt(Query.Chips.Count - 1);
                changed = true;
            }
            if (edit.RemoveAt >= 0 && edit.RemoveAt < Query.Chips.Count)
            {
                Query.Chips.RemoveAt(edit.RemoveAt);
                changed = true;
            }
            float width = Math.Max(Gui.AvailableSize.x - 8.0f, 60.0f);
            if (_field.DrawInline(width, InlineRows, out string clicked))
            {
                CommitSearchToken(clicked);
                changed = true;
            }
            return changed || SearchText != before;
        }

        // Asset mode: the chips are tags (add and remove change them); importTags are shown read-only behind the toggle.
        public void OnListGUI(ITagSource source, IReadOnlyList<string> tags, IReadOnlyList<string> importTags, string emptyHint,
            Action<string> add, Action<string> remove)
        {
            _source = source;
            _used = tags.ToHashSet();
            List<TagChip> chips = new();
            if (ShowImportTags)
                chips.AddRange(importTags.Select(t => new TagChip(t, false, true)));
            int first = chips.Count;
            chips.AddRange(tags.Select(t => new TagChip(t, false)));
            Edit edit = Draw(chips, null, tags.Count == 0 ? emptyHint : null, importTags.Count > 0);
            if (edit.Commit is not null)
                add(edit.Commit.TrimStart('+'));
            else if (edit.BackspaceOnEmpty && tags.Count > 0)
                remove(tags[^1]);
            if (edit.RemoveAt >= first && edit.RemoveAt < chips.Count)
                remove(chips[edit.RemoveAt].Tag);
        }

        private bool ApplyQueryEdit(Edit edit, string tag)
        {
            bool changed = false;
            if (edit.Commit is not null)
            {
                if (tag.Length > 0 && !Query.Chips.Any(c => c.Tag == tag))
                {
                    Query.Chips.Add(new TagChip(tag, edit.Or));
                    changed = true;
                }
            }
            else if (edit.BackspaceOnEmpty && Query.Chips.Count > 0)
            {
                Query.Chips.RemoveAt(Query.Chips.Count - 1);
                changed = true;
            }
            if (edit.RemoveAt >= 0 && edit.RemoveAt < Query.Chips.Count)
            {
                Query.Chips.RemoveAt(edit.RemoveAt);
                changed = true;
            }
            return changed;
        }

        private void CommitSearchToken(string value)
        {
            string free = FreeText(_field.Text.Text);
            _field.SetText(free.Length > 0 ? free + " " : string.Empty, true);
            bool or = value.StartsWith('+');
            string tag = value.TrimStart('+');
            tag = tag.StartsWith('@') && !tag.Contains(':') ? tag[1..] : tag;
            tag = TagQuery.Normalize(tag);
            if (tag.Length > 0 && !Query.Chips.Any(c => c.Tag == tag))
                Query.Chips.Add(new TagChip(tag, or));
        }

        private static string LastWord(string text)
        {
            if (text.Length == 0 || char.IsWhiteSpace(text[^1]))
                return string.Empty;
            int space = text.LastIndexOf(' ');
            return text[(space + 1)..];
        }

        private static string FreeText(string text)
        {
            string word = LastWord(text);
            if (word.StartsWith('@') || word.StartsWith('+'))
                text = text[..^word.Length];
            return text.Trim();
        }

        private readonly record struct Edit(int RemoveAt, string? Commit, bool Or, bool BackspaceOnEmpty);

        private Edit Draw(IReadOnlyList<TagChip> source, string? tooltip, string? hint, bool importToggle)
        {
            float width = Math.Max(Gui.AvailableSize.x - 8.0f, 60.0f);
            float lastRowWidth = width - (importToggle ? ToggleWidth : 0.0f);
            List<(TagChip Chip, float Width)> chips = source.Select(c => (c, ChipWidth(c))).ToList();

            List<List<int>> lines = new() { new List<int>() };
            float x = 0.0f;
            for (int i = 0; i < chips.Count; i++)
            {
                float w = chips[i].Width;
                if (x > 0.0f && x + w > width)
                {
                    lines.Add(new List<int>());
                    x = 0.0f;
                }
                lines[^1].Add(i);
                x += w + ChipGap;
            }
            if (x > 0.0f && lastRowWidth - x < MinFieldWidth)
                lines.Add(new List<int>());

            int removeAt = -1;
            if (lines.Count > 1)
            {
                using var canvas = Gui.Canvas("##chips_full", new Vector2(width, (lines.Count - 1) * (ChipHeight + RowGap)));
                Painter draw = canvas.Draw;
                if (tooltip is not null)
                {
                    Gui.HitArea("##chips_bg", new Rect(new Vector2(0.0f, 0.0f), canvas.Size));
                    Gui.Tooltip(tooltip);
                }
                for (int line = 0; line < lines.Count - 1; line++)
                    removeAt = DrawLine(draw, chips, lines[line], line * (ChipHeight + RowGap), removeAt);
            }

            string? commit = null;
            bool or = false;
            bool backspace = false;
            using (Gui.Horizontal(ChipGap))
            {
                List<int> last = lines[^1];
                if (last.Count > 0)
                {
                    float lastWidth = last.Sum(i => chips[i].Width + ChipGap) - ChipGap;
                    using var canvas = Gui.Canvas("##chips_last", new Vector2(lastWidth, ChipHeight + 4.0f));
                    Painter draw = canvas.Draw;
                    if (tooltip is not null)
                    {
                        Gui.HitArea("##chips_bg_last", new Rect(new Vector2(0.0f, 0.0f), canvas.Size));
                        Gui.Tooltip(tooltip);
                    }
                    removeAt = DrawLine(draw, chips, last, 2.0f, removeAt);
                }
                AutoCompleteEvent ev = _field.OnGUI(hint, 0.0f, out string value);
                if (tooltip is not null && last.Count == 0 && lines.Count == 1)
                    Gui.Tooltip(tooltip);
                if (_pendingType is not null && Gui.ItemRect.Height > 0.0f && --_pendingTypeFrames <= 0)
                {
                    _field.SetText(_pendingType, true);
                    _field.ShowList(Suggest(_pendingType));
                    _pendingType = null;
                }
                if (ev == AutoCompleteEvent.Commit)
                {
                    if (Mode == TagFieldMode.Search)
                    {
                        string typed = _field.Text.Text.Trim();
                        string word = value == typed ? LastWord(_field.Text.Text) : value;
                        if (word.StartsWith('@') || word.StartsWith('+'))
                        {
                            commit = word;
                            string free = FreeText(_field.Text.Text);
                            _field.SetText(free.Length > 0 ? free + " " : string.Empty, true);
                        }
                    }
                    else
                    {
                        or = Mode == TagFieldMode.Query && (_field.Text.Text.TrimStart().StartsWith('+') || value.StartsWith('+'));
                        commit = value;
                        _field.SetText(string.Empty, true);
                    }
                }
                else if (ev == AutoCompleteEvent.BackspaceOnEmpty)
                {
                    backspace = true;
                }
                if (importToggle)
                {
                    bool show = ShowImportTags;
                    if (Gui.IconToggle("##import_tags", show ? Icon.Tag : Icon.EyeOff, ref show, Style.Color(show ? StyleColor.Accent : StyleColor.TextDim)))
                        ShowImportTags = show;
                    Gui.Tooltip(show ? "Hide import tags" : "Show import tags (read-only, from the last import)");
                }
            }
            return new Edit(removeAt, commit, or, backspace);
        }

        private static int DrawLine(Painter draw, List<(TagChip Chip, float Width)> chips, List<int> line, float y, int removeAt)
        {
            float x = 0.0f;
            foreach (int i in line)
            {
                (TagChip chip, float w) = chips[i];
                if (DrawChip(draw, i, chip, Rect.FromXYWH(x, y, w, ChipHeight)))
                    removeAt = i;
                x += w + ChipGap;
            }
            return removeAt;
        }

        private static float ChipWidth(TagChip chip) =>
            MathF.Ceiling(Gui.MeasureText(Label(chip)).x + 8.0f + (chip.ReadOnly ? 8.0f : 16.0f) + (chip.IsAttribute ? 3.0f : 0.0f));

        private static string Label(TagChip chip) => chip.Or ? "+ " + chip.Tag : chip.Tag;

        // A small chip without a close button, for showing tags (picker rows). Returns its width.
        public static float DrawTag(Painter draw, Vector2 position, string tag, Color32? text = null, float height = 14.0f)
        {
            float w = MathF.Ceiling(Gui.MeasureText(tag).x + 10.0f);
            Rect rect = Rect.FromXYWH(position.x, position.y, w, height);
            bool attribute = tag.StartsWith('@');
            draw.RectFilled(rect, attribute ? Style.Color(StyleColor.PanelHeaderBg) : new Color32(255, 255, 255, text is null ? (byte)20 : (byte)40), height * 0.5f);
            float lineHeight = Gui.MeasureText("A").y;
            draw.Text(new Vector2(rect.min.x + 5.0f, MathF.Round(rect.min.y + (height - lineHeight) * 0.5f)), text ?? Style.Color(StyleColor.TextDim), tag);
            return w;
        }

        private static bool DrawChip(Painter draw, int index, TagChip chip, Rect rect)
        {
            const float radius = ChipHeight * 0.5f;
            Color32 text;
            float textX = rect.min.x + 8.0f;
            if (chip.IsAttribute)
            {
                Color32 edge = chip.Tag.StartsWith("@type:") ? Style.Color(StyleColor.IconData) : Style.Color(StyleColor.IconComponent);
                draw.RectFilled(rect, edge, radius);
                draw.RectFilled(new Rect(new Vector2(rect.min.x + 3.0f, rect.min.y), rect.max), Style.Color(StyleColor.PanelHeaderBg), radius);
                draw.Rect(new Rect(new Vector2(rect.min.x + 3.0f, rect.min.y), rect.max), Style.Color(StyleColor.Border), radius);
                text = Style.Color(chip.ReadOnly ? StyleColor.TextDim : StyleColor.Text);
                textX += 3.0f;
            }
            else if (chip.Or)
            {
                draw.RectFilled(rect, _orColor, radius);
                text = _orText;
            }
            else
            {
                draw.RectFilled(rect, Style.Color(StyleColor.Accent), radius);
                text = Style.Color(StyleColor.TextOnAccent);
            }
            float lineHeight = Gui.MeasureText("A").y;
            draw.Text(new Vector2(textX, MathF.Round(rect.min.y + (ChipHeight - lineHeight) * 0.5f)), text, Label(chip));
            if (chip.ReadOnly)
                return false;

            Rect close = Rect.FromXYWH(rect.max.x - 15.0f, rect.min.y + 2.0f, 13.0f, ChipHeight - 4.0f);
            Result hit;
            using (Gui.Id(index))
                hit = Gui.HitArea("##chip_close", close);
            Gui.Tooltip("Remove " + chip.Tag);
            Vector2 c = close.Center;
            Color32 cross = text;
            if (!hit.Hovered())
                cross.a = 170;
            else
                draw.CircleFilled(c, 6.0f, new Color32(255, 255, 255, 40));
            draw.Line(new Vector2(c.x - 3.0f, c.y - 3.0f), new Vector2(c.x + 3.0f, c.y + 3.0f), cross, 1.2f);
            draw.Line(new Vector2(c.x + 3.0f, c.y - 3.0f), new Vector2(c.x - 3.0f, c.y + 3.0f), cross, 1.2f);
            return hit.Clicked();
        }

        private IEnumerable<Suggestion> Suggest(string text)
        {
            if (_source is null)
                return Array.Empty<Suggestion>();
            if (Mode == TagFieldMode.Search)
                return SuggestSearch(LastWord(text));
            string typed = text.Trim();
            bool or = typed.StartsWith('+');
            string query = TagQuery.Normalize(or ? typed[1..] : typed);
            if (query.Length == 0)
                return Array.Empty<Suggestion>();
            bool attribute = query.StartsWith('@');
            if (Mode == TagFieldMode.Asset && (attribute || or))
                return Array.Empty<Suggestion>();
            return Matching(attribute ? _source.AttributeTags() : _source.UserTags(), query, attribute).Select(t => ToSuggestion(t, t.Tag));
        }

        private IEnumerable<Suggestion> SuggestSearch(string word)
        {
            if (_source is null || word.Length == 0 || (word[0] != '@' && word[0] != '+'))
                yield break;
            char prefix = word[0];
            string query = TagQuery.Normalize(word[1..]);
            bool attribute = query.StartsWith('@') || query.Contains(':');
            if (!attribute)
                foreach (TagCount tag in Matching(_source.UserTags(), query, false))
                    yield return ToSuggestion(tag, (prefix == '+' ? "+" : "@") + tag.Tag);
            string attributeQuery = query.StartsWith('@') ? query : "@" + query;
            foreach (TagCount tag in Matching(_source.AttributeTags(), attributeQuery, true))
                yield return ToSuggestion(tag, (prefix == '+' ? "+" : string.Empty) + tag.Tag);
        }

        private Suggestion ToSuggestion(TagCount tag, string value) =>
            new(value, tag.Count.ToString(), _source?.IconOf(tag.Tag) ?? Icon.Tag, _source?.ColorOf(tag.Tag) ?? Style.Color(StyleColor.Icon));

        private IEnumerable<TagCount> Matching(IReadOnlyList<TagCount> source, string query, bool attribute)
        {
            List<TagCount> prefix = new();
            List<TagCount> contains = new();
            foreach (TagCount tag in source)
            {
                if (_used is not null && _used.Contains(tag.Tag))
                    continue;
                if (query.Length == 0 || query == "@" || tag.Tag.StartsWith(query, StringComparison.OrdinalIgnoreCase))
                    prefix.Add(tag);
                else if (!attribute && tag.Tag.Contains(query, StringComparison.OrdinalIgnoreCase))
                    contains.Add(tag);
                else if (attribute && query.Length > 1 && tag.Tag[(tag.Tag.IndexOf(':') + 1)..].Contains(query[1..], StringComparison.OrdinalIgnoreCase))
                    contains.Add(tag);
            }
            return prefix.Concat(contains);
        }
    }
}
