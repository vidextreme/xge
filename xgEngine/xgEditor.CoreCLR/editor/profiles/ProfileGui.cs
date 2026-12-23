// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Rows and small glyphs of the Build Profiles panel. Every row leaves room at its left for the square that says whether
    // the profile has its own value.
    internal static class ProfileGui
    {
        public const float Gutter = 16.0f;
        public const float RowHeight = 22.0f;
        public const float ButtonHeight = 22.0f;
        public const float ListRowHeight = 24.0f;
        public const string MixedText = "Mixed";
        private const float SegmentGap = 2.0f;

        private static readonly Color32 _stripe = new(255, 255, 255, 11);
        public static readonly Color32 Orange = new(217, 138, 58, 255);
        public static readonly Color32 Green = new(111, 191, 115, 255);
        public static readonly Color32 Blue = new(110, 170, 230, 255);

        private static readonly Dictionary<string, (TextBuffer Buffer, string Shown)> _texts = new();
        private static readonly Dictionary<(string, int), string[]> _wrapped = new();
        private static string _activeField = string.Empty;

        public static Color32 LevelColor(CheckLevel level) => level switch
        {
            CheckLevel.Error => KitGui.ErrorText,
            CheckLevel.Warning => KitGui.WarnColor,
            _ => KitGui.OkColor,
        };

        public static void LevelIcon(Painter draw, CheckLevel level, Vector2 center, float size = 13.0f)
        {
            if (level == CheckLevel.Ok)
            {
                Color32 color = LevelColor(level);
                draw.Circle(center, size * 0.45f, color, 1.2f);
                draw.Polyline(stackalloc Vector2[] { center + new Vector2(-2.6f, 0.2f), center + new Vector2(-0.7f, 2.1f), center + new Vector2(2.8f, -1.9f) }, color, false, 1.4f);
                return;
            }
            draw.Icon(level == CheckLevel.Error ? Icon.Error : Icon.Warning, center, size, LevelColor(level));
        }

        public static void SystemIcon(Painter draw, BuildSystem system, Vector2 center, float size, Color32 color)
        {
            if (system != BuildSystem.Windows)
            {
                draw.Icon(system == BuildSystem.Linux ? Icon.Console : Icon.View, center, size, color);
                return;
            }
            float pane = MathF.Round(size * 0.42f);
            foreach ((float x, float y) in new[] { (-pane - 0.5f, -pane - 0.5f), (0.5f, -pane - 0.5f), (-pane - 0.5f, 0.5f), (0.5f, 0.5f) })
                draw.RectFilled(Rect.FromXYWH(center.x + x, center.y + y, pane, pane), color);
        }

        public static string Megabytes(long bytes) => FormattableString.Invariant($"{bytes / 1048576.0:0.0} MB");

        public static string BuildName(bool development) => development ? "Development" : "Release";

        // "Today 14:05", "Yesterday 09:30" or the date.
        public static string When(DateTime time)
        {
            DateTime local = time.ToLocalTime();
            int days = (DateTime.Now.Date - local.Date).Days;
            return days switch { 0 => "Today", 1 => "Yesterday", _ => local.ToString("yyyy-MM-dd") } + local.ToString(" HH:mm");
        }

        // ------------------------------------------------------------
        // Rows
        // ------------------------------------------------------------

        // The background of every second row.
        public static void Stripe(Painter draw, Rect row, int index)
        {
            if (index % 2 == 1)
                draw.RectFilled(row, _stripe);
        }

        // A row of a drop-down list: a system's icon (or icon), the label and a dim note at the right.
        public static bool ListRow(Painter draw, int index, float y, float width, string label, bool on, BuildSystem? system, Icon icon = Icon.Settings, string note = "")
        {
            Rect rect = Rect.FromXYWH(4.0f, y, width, ListRowHeight - 2.0f);
            Result hit = Gui.HitArea("##list_row" + index, rect);
            ToggleButton.Background(draw, rect, on, true, hit.Hovered(), false);
            Color32 color = Style.Color(on ? StyleColor.TextOnAccent : StyleColor.Text);
            Vector2 center = new(17.0f, rect.Center.y);
            if (system is { } os)
                SystemIcon(draw, os, center, 13.0f, on ? color : Blue);
            else
                draw.Icon(icon, center, 13.0f, Style.Color(StyleColor.Icon));
            float text = KitGui.TextY(y, ListRowHeight - 2.0f), right = 4.0f + width - 6.0f;
            if (note.Length > 0)
            {
                right -= Gui.MeasureText(note).x;
                draw.Text(new Vector2(right, text), on ? color : Style.Color(StyleColor.TextDim), note);
            }
            draw.PushClip(Rect.FromXYWH(30.0f, y, right - 34.0f, ListRowHeight));
            draw.Text(new Vector2(30.0f, text), color, label);
            draw.PopClip();
            return hit.Clicked();
        }

        // A property row of the UI kit, moved past the gutter.
        public static void Row(Action draw)
        {
            Gui.SetCursorX(Gui.CursorPosition.x + Gutter);
            draw();
        }

        // A row for a setting the project has too. The square switches between the project's value (dimmed) and the
        // profile's own. own is null when only some of the selected profiles have their own.
        public static void Own(string key, bool? own, bool many, string projectValue, Action take, Action release, Action draw)
        {
            float left = Gui.CursorPosition.x;
            draw();
            Rect item = Gui.ItemRect;
            Painter painter = Gui.Draw;
            if (own == false)
                painter.RectFilled(new Rect(new Vector2(left + Gutter, item.min.y), item.max), new Color32(41, 41, 41, 120));
            Rect box = Rect.FromXYWH(left + 2.0f, MathF.Round(item.Center.y) - 4.0f, 8.0f, 8.0f);
            Result hit = Gui.HitArea("##own_" + key, Rect.FromXYWH(left, item.min.y, Gutter - 2.0f, item.Height));
            string whose = many ? "These profiles have their" : "This profile has its";
            Gui.Tooltip(own switch
            {
                true => $"{whose} own value. Click to use the project's again: {projectValue}",
                false => $"Uses the project's value. Changing it, or a click here, gives {(many ? "these profiles their" : "this profile its")} own",
                _ => "Some of these profiles have their own value. Click to give each its own",
            });
            if (own == true)
                painter.RectFilled(box, Style.Color(StyleColor.Accent), 1.0f);
            else if (own is null)
                painter.RectFilled(Rect.FromXYWH(box.min.x + 2.0f, box.Center.y - 1.0f, 4.0f, 2.0f), Style.Color(StyleColor.AccentHover));
            painter.Rect(box, Style.Color(own != false ? StyleColor.AccentHover : hit.Hovered() ? StyleColor.Text : StyleColor.TextDim), 1.0f);
            if (!hit.Clicked())
                return;
            if (own == true)
                release();
            else
                take();
        }

        // What a toggle or one of several choices gets when only some of the selected profiles have it.
        public static void HalfLit(Painter draw, Rect rect)
        {
            Color32 fill = Style.Color(StyleColor.Accent);
            fill.a = 60;
            draw.RectFilled(rect, fill, 2.0f);
            draw.Rect(rect, Style.Color(StyleColor.Accent), 2.0f);
        }

        // A label and one button per choice. isOn says whether the selected profiles have a choice: all, none or (null) some.
        // Returns the clicked one, or -1.
        public static int Segments(string id, string label, Func<int, bool?> isOn, IReadOnlyList<string> choices, IReadOnlyList<string>? tooltips = null, string? tooltip = null, float gutter = Gutter)
        {
            float width = MathF.Max(Gui.AvailableSize.x, 160.0f);
            using var canvas = Gui.Canvas(id, new Vector2(width, RowHeight));
            float x = Label(canvas.Draw, label, width, tooltip, gutter);
            float each = (width - x - SegmentGap * (choices.Count - 1)) / choices.Count;
            int clicked = -1;
            for (int i = 0; i < choices.Count; i++)
            {
                Rect rect = Rect.FromXYWH(x + i * (each + SegmentGap), 0.0f, each, RowHeight);
                bool? on = isOn(i);
                if (ToggleButton.Draw(canvas.Draw, id + i, rect, Icon.None, null, choices[i], null, tooltips is null ? null : tooltips[i], on == true, true, ToggleDot.Radio).Clicked())
                    clicked = i;
                if (on is null)
                    HalfLit(canvas.Draw, rect);
            }
            return clicked;
        }

        // A drop-down list in a Row; with mixed it shows that the selected profiles differ until one is picked.
        public static bool Combo(string label, ref int index, IReadOnlyList<string> items, bool mixed)
        {
            if (!mixed)
                return Gui.Combo(label, ref index, items);
            float left = Gui.CursorPosition.x, width = MathF.Max(Gui.AvailableSize.x, 120.0f);
            int picked = -1;
            bool changed = Gui.Combo(label, ref picked, items) && picked >= 0;
            Rect item = Gui.ItemRect;
            Gui.Draw.Text(new Vector2(left - Gutter + KitGui.LabelWidth(width + Gutter) + 7.0f, KitGui.TextY(item.min.y, item.Height)), Style.Color(StyleColor.TextDim), MixedText);
            if (changed)
                index = picked;
            return changed;
        }

        // Test hook: the id of a list to open.
        internal static string HookList = string.Empty;

        // A drop-down list whose entries say what they are for. index is the shown entry, or -1 when the selected profiles
        // differ. Returns the clicked one, or -1.
        public static int NoteList(string id, string label, int index, IReadOnlyList<(string Label, string Note)> entries, Icon icon, string tooltip, float gutter = Gutter)
        {
            float width = MathF.Max(Gui.AvailableSize.x, 160.0f), x;
            bool open;
            using (var canvas = Gui.Canvas("##" + id, new Vector2(width, RowHeight)))
            {
                x = Label(canvas.Draw, label, width, tooltip, gutter);
                Rect rect = Rect.FromXYWH(x, 0.0f, width - x, RowHeight);
                Result hit = Gui.HitArea("##field_" + id, rect);
                float middle = RowHeight * 0.5f;
                canvas.Draw.RectFilled(rect, Style.Color(StyleColor.SegmentBg), 2.0f);
                canvas.Draw.Rect(rect, Style.Color(hit.Hovered() ? StyleColor.AccentHover : StyleColor.Border), 2.0f);
                canvas.Draw.Text(new Vector2(x + 7.0f, KitGui.TextY(0.0f, RowHeight)), Style.Color(index < 0 ? StyleColor.TextDim : StyleColor.Text), index < 0 ? MixedText : entries[index].Label);
                canvas.Draw.TriangleFilled(new Vector2(width - 16.0f, middle - 2.0f), new Vector2(width - 8.0f, middle - 2.0f), new Vector2(width - 12.0f, middle + 3.0f), Style.Color(StyleColor.TextDim));
                open = hit.Clicked();
            }
            Rect field = Gui.ItemRect;
            if (open || HookList == id)
            {
                HookList = string.Empty;
                Gui.OpenPopup(id);
            }
            float inner = MathF.Max(field.Width, entries.Max(e => Gui.MeasureText(e.Label).x + Gui.MeasureText(e.Note).x) + 64.0f);
            using var popup = Gui.Popup(id, new Vector2(field.max.x - inner, field.max.y + 2.0f), new Vector2(inner, 0.0f));
            if (!popup.IsOpen)
                return -1;
            int picked = -1;
            using var rows = Gui.Canvas("##rows_" + id, new Vector2(inner, entries.Count * ListRowHeight + 6.0f));
            for (int i = 0; i < entries.Count; i++)
                if (ListRow(rows.Draw, i, 4.0f + i * ListRowHeight, inner - 8.0f, entries[i].Label, i == index, null, icon, entries[i].Note))
                    picked = i;
            if (picked >= 0)
                Gui.ClosePopup();
            return picked;
        }

        // Draws a row's label and returns where its value starts.
        public static float Label(Painter draw, string label, float width, string? tooltip = null, float gutter = Gutter)
        {
            float x = KitGui.LabelWidth(width);
            draw.Text(new Vector2(gutter, KitGui.TextY(0.0f, RowHeight)), Style.Color(StyleColor.TextDim), label);
            if (tooltip is not null)
            {
                Gui.HitArea("##label_" + label, Rect.FromXYWH(gutter, 0.0f, x - gutter, RowHeight));
                Gui.Tooltip(tooltip);
            }
            return x;
        }

        // The buffer of a text field, which follows the value unless it is being typed.
        private static TextBuffer Follow(string id, string value)
        {
            if (!_texts.TryGetValue(id, out var text))
                _texts[id] = text = (new TextBuffer(1024), string.Empty);
            if (text.Shown != value)
            {
                text.Buffer.Text = value;
                _texts[id] = (text.Buffer, value);
            }
            return text.Buffer;
        }

        public static bool Text(string id, string label, string value, out string changed)
        {
            TextBuffer buffer = Follow(id, value);
            using (Gui.Id(id))
                if (Gui.Field(label, buffer))
                {
                    _texts[id] = (buffer, changed = buffer.Text);
                    return true;
                }
            changed = value;
            return false;
        }

        // A text row for several profiles. commit hands the text over on Enter or when the field is left, instead of as it is
        // typed.
        public static bool SharedText(string id, string label, string value, bool mixed, bool commit, string tooltip, out string changed)
        {
            float width = MathF.Max(Gui.AvailableSize.x, 160.0f), start = KitGui.LabelWidth(width);
            using var row = Gui.Horizontal(0.0f);
            using (var name = Gui.Canvas("##label_" + id, new Vector2(start, RowHeight)))
                Label(name.Draw, label, width, tooltip);
            string shown = mixed ? string.Empty : value, hint = mixed ? MixedText : string.Empty;
            return commit ? CommitText(id, hint, shown, width - start, out changed) : PlainText(id, hint, shown, width - start, out changed);
        }

        // A field without a label of its own, in a Horizontal row. Returns true when the text changed.
        public static bool PlainText(string id, string hint, string value, float width, out string changed)
        {
            TextBuffer buffer = Follow(id, value);
            if (Gui.TextField("##" + id, buffer, hint, width))
            {
                _texts[id] = (buffer, changed = buffer.Text);
                return true;
            }
            changed = value;
            return false;
        }

        // A field that hands its text over on Enter or when it is left. typed is what it holds now.
        public static bool CommitText(string id, string hint, string value, float width, out string typed)
        {
            TextBuffer buffer = Follow(id, value);
            bool typing = _activeField == id;
            bool active = (Gui.TextField("##" + id, buffer, hint, width, TextFieldFlags.None) & Result.Active) != 0;
            _activeField = active ? id : typing ? string.Empty : _activeField;
            typed = buffer.Text.Trim();
            return typing && !active && typed != value;
        }

        // A field that hands its text over on Enter and empties itself.
        public static string? Enter(string id, string hint, float width)
        {
            TextBuffer buffer = Follow(id, string.Empty);
            bool typing = _activeField == id;
            Result result = Gui.TextField("##" + id, buffer, hint, width, TextFieldFlags.None);
            _activeField = (result & Result.Active) != 0 ? id : typing ? string.Empty : _activeField;
            if (!typing || !Gui.KeyPressed(Key.Enter, false) || buffer.Text.Trim().Length == 0)
                return null;
            string text = buffer.Text.Trim();
            buffer.Text = string.Empty;
            return text;
        }

        // ------------------------------------------------------------
        // Text
        // ------------------------------------------------------------

        // text in lines that fit the width.
        public static string[] Wrap(string text, float width)
        {
            int room = Math.Max((int)width, 40);
            if (_wrapped.TryGetValue((text, room), out string[]? lines))
                return lines;
            if (_wrapped.Count > 512)
                _wrapped.Clear();
            List<string> made = new();
            string line = string.Empty;
            foreach (string word in text.Split(' '))
            {
                string longer = line.Length == 0 ? word : line + " " + word;
                if (line.Length > 0 && Gui.MeasureText(longer).x > room)
                {
                    made.Add(line);
                    longer = word;
                }
                line = longer;
            }
            made.Add(line);
            return _wrapped[(text, room)] = made.ToArray();
        }

        // A dim paragraph.
        public static void Note(string id, string text, Color32? color = null, float gutter = Gutter)
        {
            float width = MathF.Max(Gui.AvailableSize.x, 80.0f), line = Gui.MeasureText("Ag").y;
            string[] lines = Wrap(text, width - gutter);
            using var canvas = Gui.Canvas(id, new Vector2(width, lines.Length * line + 4.0f));
            for (int i = 0; i < lines.Length; i++)
                canvas.Draw.Text(new Vector2(gutter, 2.0f + i * line), color ?? Style.Color(StyleColor.TextDim), lines[i]);
        }
    }
}
