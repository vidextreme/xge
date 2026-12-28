// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Choreo Graphs by GUID for reading: the open one as it is being edited, else the file.
    internal static class ChoreoGraphFiles
    {
        private static readonly Dictionary<string, (long Stamp, ChoreoGraphData Data)> _read = new(StringComparer.OrdinalIgnoreCase);

        public static ChoreoGraphData? Get(string guid)
        {
            if (guid.Length == 0 || ProjectService.Assets is not { } assets || assets.PathOf(guid) is not { } path)
                return null;
            foreach (IAssetDriver draft in AssetDrafts.All)
                if (draft is ChoreoGraphDriver { Error: null } open && open.Path == path)
                    return open.Graph;
            string full = assets.FullPath(path);
            try
            {
                long stamp = File.GetLastWriteTimeUtc(full).Ticks;
                if (_read.TryGetValue(guid, out var known) && known.Stamp == stamp)
                    return known.Data;
                ChoreoGraphData data = ChoreoGraphAsset.Read(full).Data;
                _read[guid] = (stamp, data);
                return data;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException)
            {
                return null;
            }
        }
    }

    // The strip and ◆ before a value that is set here, over a Step asset or a Choreo Graph. Clicking ◆ reverts it, a right
    // click opens the field's menu, and the link icon shows on hover when the value can read the Blackboard.
    internal sealed class ChoreoRowMarks : IPropertyRowDecorator
    {
        public const float Indent = 16.0f;

        public bool Own;
        public bool Linkable;
        public string LinkTooltip = "Read this value from the Blackboard";
        public string Tooltip = string.Empty;
        public Action? Revert;
        public Action? Menu;

        public float LabelIndent(SerializedProperty property) => property.Depth == 0 ? Indent : 0.0f;
        public float FieldIndent(string field) => Indent;
        public bool Decorate(SerializedProperty property, Rect row, bool rightClicked) => property.Depth == 0 && Mark(property.Name, row, rightClicked);
        public bool DecorateField(string field, Rect row, bool rightClicked) => Mark(field, row, rightClicked);

        private bool Mark(string field, Rect row, bool rightClicked)
        {
            Painter draw = Gui.Draw;
            float height = MathF.Min(row.Height, 22.0f);
            Vector2 center = new(row.min.x + 9.0f, row.min.y + height * 0.5f);
            Vector2 mouse = Gui.MousePosition;
            bool over = mouse.x >= row.min.x && mouse.x < row.max.x && mouse.y >= row.min.y && mouse.y < row.min.y + height;
            if (Own)
                draw.RectFilled(Rect.FromXYWH(row.min.x, row.min.y + 1.0f, 2.0f, row.Height - 2.0f), ChoreoGraphView.OverrideColor);
            if (Own || Linkable && over)
            {
                Result hit;
                using (Gui.Id(field))
                    hit = Gui.HitArea("##choreo_mark", Rect.FromXYWH(row.min.x - 1.0f, row.min.y, Indent, height));
                if (Own)
                {
                    float r = hit.Hovered() ? 5.0f : 4.0f;
                    draw.TriangleFilled(new Vector2(center.x, center.y - r), new Vector2(center.x + r, center.y), new Vector2(center.x - r, center.y), ChoreoGraphView.OverrideColor);
                    draw.TriangleFilled(new Vector2(center.x - r, center.y), new Vector2(center.x + r, center.y), new Vector2(center.x, center.y + r), ChoreoGraphView.OverrideColor);
                    Gui.Tooltip($"{Tooltip}\nClick to revert, right-click for more");
                }
                else
                {
                    draw.Icon(Icon.Link, center, 11.0f, Style.Color(hit.Hovered() ? StyleColor.Text : StyleColor.TextDim));
                    Gui.Tooltip(LinkTooltip);
                }
                if (hit.Clicked())
                {
                    if (Own)
                        Revert?.Invoke();
                    else
                        Menu?.Invoke();
                    return true;
                }
                rightClicked |= (hit & Result.RightClicked) != 0;
            }
            if (!rightClicked || Menu is null)
                return false;
            Menu();
            return true;
        }
    }

    // Field rows the Choreo Graph Editor, the Step asset Inspector and the Choreo Driver share.
    internal static class ChoreoFields
    {
        private static readonly Dictionary<string, (TextBuffer Buffer, string Shown)> _texts = new();

        // A one-line text; true when the user changed it.
        public static bool Text(string id, string label, string value, out string edited, int capacity = 256)
        {
            if (!_texts.TryGetValue(id, out (TextBuffer Buffer, string Shown) text))
            {
                if (_texts.Count > 200)
                    _texts.Clear();
                text = (new TextBuffer(capacity) { Text = value }, value);
            }
            if (text.Shown != value)
            {
                text.Buffer.Text = value;
                text.Shown = value;
            }
            bool changed = Gui.Field(label, text.Buffer);
            edited = changed ? text.Buffer.Text : value;
            _texts[id] = (text.Buffer, edited);
            return changed && edited != value;
        }

        // A text of several lines.
        public static bool Lines(string id, string value, float height, string hint, out string edited)
        {
            if (!_texts.TryGetValue(id, out (TextBuffer Buffer, string Shown) text))
                text = (new TextBuffer(2048) { Text = value }, value);
            if (text.Shown != value)
            {
                text.Buffer.Text = value;
                text.Shown = value;
            }
            bool changed = (Gui.TextBox("##" + id, text.Buffer, hint, new Vector2(0.0f, height)) & Result.Changed) != 0;
            edited = changed ? text.Buffer.Text.Replace("\r", string.Empty) : value;
            _texts[id] = (text.Buffer, edited);
            return changed && edited != value;
        }

        // Text over as many lines as it needs.
        public static void Wrapped(string id, string text, Color32 color, float indent = 0.0f)
        {
            float width = MathF.Max(Gui.AvailableSize.x - indent - 4.0f, 60.0f);
            float lineHeight = MathF.Ceiling(Gui.MeasureText("A").y) + 2.0f;
            List<string> lines = new();
            foreach (string paragraph in text.Split('\n'))
            {
                string line = string.Empty;
                foreach (string word in paragraph.Split(' '))
                {
                    string longer = line.Length == 0 ? word : $"{line} {word}";
                    if (line.Length > 0 && Gui.MeasureText(longer).x > width)
                    {
                        lines.Add(line);
                        line = word;
                    }
                    else
                        line = longer;
                }
                lines.Add(line);
            }
            using CanvasScope canvas = Gui.Canvas(id, new Vector2(width + indent, lines.Count * lineHeight));
            for (int i = 0; i < lines.Count; i++)
                canvas.Draw.Text(new Vector2(indent, i * lineHeight), color, lines[i]);
        }

        // Any saved value, drawn with the drawer its type has.
        public static bool Value(string id, string label, Type live, ICustomAttributeProvider? attributes, JsonNode? value, out JsonNode? edited)
        {
            edited = null;
            ValueHolder holder = new() { Value = ChoreoScripts.ReadValue(value?.ToJsonString(), live) };
            string? before = ChoreoScripts.WriteValue(holder.Value, live);
            EditorGUI.PropertyField(ValueProperty.Create(holder, id, live, attributes), label);
            string? after = ChoreoScripts.WriteValue(holder.Value, live);
            if (after == before)
                return false;
            edited = after is null ? null : JsonNode.Parse(after);
            return true;
        }

        // A parameter of a Step or condition as its {type, value} field.
        public static bool Param(string id, string key, ChoreoParamDesc param, bool condition, JsonNode? field, out JsonNode? edited)
        {
            edited = null;
            if (ChoreoScripts.Param(key, param.Name, condition) is not { } live)
            {
                Gui.PropertyLabel(param.Label, "missing");
                return false;
            }
            if (!Value(id, param.Label, live.Type, live.Attributes, (field as JsonObject)?["value"], out JsonNode? value))
                return false;
            edited = new JsonObject { ["type"] = param.Type, ["value"] = value };
            return true;
        }

        public static bool Combo(string label, int current, IReadOnlyList<string> items, out int picked, Func<int, InfoCard?>? cards = null)
        {
            picked = current;
            return Gui.Combo(label, ref picked, items, cards) && picked != current;
        }

        public static bool Pick<TEnum>(string label, TEnum value, string[] names, out TEnum picked, Func<int, InfoCard?>? cards = null) where TEnum : struct, Enum
        {
            TEnum[] values = Enum.GetValues<TEnum>();
            bool changed = Combo(label, Array.IndexOf(values, value), names, out int at, cards);
            picked = at >= 0 && at < values.Length ? values[at] : value;
            return changed;
        }

        // Two or three buttons side by side; returns the one clicked, or -1.
        public static int Buttons(string id, params (Icon Icon, string Label, string Tooltip, bool Enabled)[] buttons)
        {
            float width = MathF.Max(Gui.AvailableSize.x, 90.0f), cell = width / buttons.Length;
            int clicked = -1;
            using CanvasScope canvas = Gui.Canvas(id, new Vector2(width, 22.0f));
            for (int i = 0; i < buttons.Length; i++)
                if (ToggleButton.Draw(canvas.Draw, $"##b{i}", Rect.FromXYWH(i * cell + 1.0f, 0.0f, cell - 2.0f, 22.0f), buttons[i].Icon, null, buttons[i].Label, null, buttons[i].Tooltip,
                        false, buttons[i].Enabled, ToggleDot.None).Clicked() && buttons[i].Enabled)
                    clicked = i;
            return clicked;
        }
    }

    // Where a Step or condition is declared in the project's scripts, without holding its type.
    internal static class ChoreoScriptFiles
    {
        private static readonly Dictionary<string, ScriptLocator.ScriptFile?> _files = new();
        private static int _generation = -1;

        public static ScriptLocator.ScriptFile? Find(string key)
        {
            if (_generation != ChoreoScripts.Generation)
            {
                _generation = ChoreoScripts.Generation;
                _files.Clear();
            }
            if (_files.TryGetValue(key, out ScriptLocator.ScriptFile? known))
                return known;
            return _files[key] = Locate(key);
        }

        private static ScriptLocator.ScriptFile? Locate(string key)
        {
            int comma = key.IndexOf(',');
            if (comma < 0)
                return null;
            string name = key[..comma].Trim(), assemblyName = key[(comma + 1)..].Trim();
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly.GetName().Name != assemblyName)
                    continue;
                if (assembly.GetType(name) is { } type)
                    return ScriptLocator.Find(type);
                int dot = name.LastIndexOf('.');
                if (dot <= 0 || assembly.GetType(name[..dot]) is not { } owner || ScriptLocator.Find(owner) is not { } file)
                    continue;
                return file with { Line = LineOf(file.FullPath, name[(dot + 1)..], file.Line) };
            }
            return null;
        }

        private static int LineOf(string path, string method, int from)
        {
            try
            {
                int number = 0;
                foreach (string line in File.ReadLines(path))
                    if (++number > from && System.Text.RegularExpressions.Regex.IsMatch(line, $@"^\s*[\w<>\[\]\s,.]+\s{System.Text.RegularExpressions.Regex.Escape(method)}\s*\("))
                        return number;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
            return from;
        }
    }
}
