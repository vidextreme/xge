// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The Values tab: a row per value a mood can set and a column per entry that counts, lowest first, then the result as
    // the renderer and the audio system report it. Values that something above covers are grey.
    public sealed partial class MoodMapPanel
    {
        private const float ValueRow = 20.0f;
        private const float NameWidth = 170.0f;
        private const float ColumnWidth = 118.0f;
        private static readonly string[] _tonemapNames = Enum.GetNames<TonemapCurve>();

        private sealed record Column(string Title, string Node, MoodLayer Layer, int Priority, float Weight, ResourceGUID Mood, ulong Script);

        private readonly record struct Row(string Label, string Type, string Setting, ulong Instance, RenderFeatureTypeInfo? Info, RenderFeatureSettingInfo? Data)
        {
            public bool IsChoice => Data is { } data && (data.Type == RenderSettingType.Bool || data.Name == PipelineAsset.TonemapSetting);
        }

        private List<Column> Columns()
        {
            ResourceGUID project = ResourceID.TryParse(PipelineRuntime.ProjectMood, out ResourceID id) ? id.File : default;
            List<Column> columns = new() { new Column("Project", "project", MoodLayer.Project, 0, 1.0f, project, 0) };
            MoodStackEntry[] looks = _entries.Where(e => e.Layer == MoodLayer.Scene).ToArray();
            uint inUse = InUse;
            if (looks.Length > 1)
            {
                MoodStackEntry last = looks[^1];
                columns.Add(new Column(last.Id != 0 ? MoodMap.SceneName((uint)last.Id) : MoodPreviewer.Node == "project" ? "Project Only" : "No Scene", $"scene:{last.Id}", MoodLayer.Scene, 0, last.Weight, last.Mood, 0));
            }
            else if (inUse != 0 && _scenes.FirstOrDefault(s => s.Id == inUse) is { Mood.IsZero: false } scene)
                columns.Add(new Column(MoodMap.SceneName(inUse), $"scene:{inUse}", MoodLayer.Scene, 0, 1.0f, scene.Mood, 0));
            foreach (MoodStackEntry entry in _entries)
                if (entry.Weight > 0.0f && entry.Layer is MoodLayer.Zone)
                    columns.Add(new Column(ActorTree.GetName(new ActorID(entry.Actor)), $"zone:{entry.Actor}", entry.Layer, entry.Priority, entry.Weight, entry.Mood, 0));
                else if (entry.Weight > 0.0f && entry.Layer is MoodLayer.Script)
                    columns.Add(new Column(ScriptName(entry), $"script:{entry.Id}", entry.Layer, entry.Priority, entry.Weight, entry.Mood, entry.Script));
            return columns;
        }

        private static List<Row> Rows()
        {
            List<Row> rows = new();
            foreach (string section in new[] { Moods.EnvironmentSection, Moods.OutputSection })
                if (PipelineTypes.Section(section) is { } type)
                    rows.AddRange(type.Settings.Select(s => new Row(s.DisplayName, section, s.Name, 0, type, s)));
            foreach ((RenderFeatureTypeInfo type, ulong instance) in MoodCards.Features)
                rows.AddRange(type.Settings.Where(s => s.InMood).Select(s => new Row($"{type.DisplayName} {s.DisplayName}", type.Id, s.Name, instance, type, s)));
            rows.Add(new Row("Reverb Wet", Moods.ReverbSection, "Wet", 0, null, null));
            rows.Add(new Row("Reverb Decay", Moods.ReverbSection, "Decay", 0, null, null));
            return rows;
        }

        // What a mood sets, with unapplied edits; null when it leaves the value alone.
        private static float[]? Own(ResourceGUID mood, ulong script, in Row row)
        {
            if (script != 0)
                return Moods.GetMadeValue(script, row.Type, row.Setting);
            if (mood.IsZero || MoodDraft.Of(mood.ToString())?.Draft is not { } asset)
                return null;
            if (row.Type == Moods.ReverbSection)
                return asset.Audio ? new[] { row.Setting == "Wet" ? asset.Wet : asset.Decay } : null;
            return asset.Visuals ? asset.Find(row.Type)?.Find(row.Setting)?.Value : null;
        }

        private static float[]? Default(in Row row) =>
            row.Info is null || row.Data is null ? null : (row.Instance != 0 ? RenderFeatures.GetSetting(row.Instance, row.Setting) : null) ?? SettingFields.Default(row.Info, row.Data);

        private float[]? ResultOf(in Row row)
        {
            if (row.Type == Moods.ReverbSection)
                return Audio.MoodReverbAt(MoodMap.Ear) is { } reverb ? new[] { row.Setting == "Wet" ? reverb.Wet : reverb.Decay } : null;
            return row.Instance != 0 ? RenderFeatures.GetSettingAt(row.Instance, row.Setting, _eye) : Moods.ValueAt(row.Type, row.Setting, _eye);
        }

        private void DrawValues(Vector2 size)
        {
            using var area = Gui.ScrollArea("##mood_values", size, ScrollAreaFlags.Horizontal);
            if (!area.IsOpen)
                return;
            List<Column> columns = Columns();
            List<Row> rows = Rows();
            float width = MathF.Max(NameWidth + (columns.Count + 1) * ColumnWidth, size.x - 16.0f);
            using var canvas = Gui.Canvas("##mood_table", new Vector2(width, (rows.Count + 1) * ValueRow + 2.0f));
            Painter draw = canvas.Draw;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, ValueRow), Style.Color(StyleColor.PanelHeaderBg));
            Cell(draw, 0.0f, 0.0f, NameWidth, "Value", Style.Color(StyleColor.TextDim));
            for (int i = 0; i < columns.Count; i++)
            {
                Column column = columns[i];
                Rect title = Rect.FromXYWH(NameWidth + i * ColumnWidth, 0.0f, ColumnWidth, ValueRow);
                Result hit = Gui.HitArea("##column_" + column.Node, title);
                Gui.Tooltip(column.Script != 0 ? "A mood made by a script" : $"{column.Title}: {MoodMap.NameOf(column.Mood)}, {Percent(column.Weight)}. Click to select it");
                Cell(draw, title.min.x, 0.0f, ColumnWidth, column.Layer == MoodLayer.Project ? column.Title : $"{column.Title} {Percent(column.Weight)}", hit.Hovered() ? new Color32(134, 168, 221, 255) : Style.Color(StyleColor.Text));
                if (hit.Clicked())
                    Pick(column.Node);
            }
            float result = NameWidth + columns.Count * ColumnWidth;
            using (Gui.Font(FontStyle.Bold))
                Cell(draw, result, 0.0f, ColumnWidth, "Result", _resultTile);

            MoodStackEntry[] looks = _entries.Where(e => e.Layer == MoodLayer.Scene).ToArray();
            for (int r = 0; r < rows.Count; r++)
            {
                Row row = rows[r];
                float y = (r + 1) * ValueRow;
                if (r % 2 == 1)
                    draw.RectFilled(Rect.FromXYWH(0.0f, y, width, ValueRow), new Color32(255, 255, 255, 6));
                Cell(draw, 0.0f, y, NameWidth, row.Label, Style.Color(StyleColor.TextDim));
                float[]?[] values = columns.Select(c => Own(c.Mood, c.Script, row)).ToArray();
                values[0] ??= Default(row);
                bool covered = false;
                for (int i = columns.Count - 1; i >= 0; i--)
                {
                    Column column = columns[i];
                    bool fades = column.Layer == MoodLayer.Scene && looks.Length > 1;
                    int[] group = Enumerable.Range(0, columns.Count).Where(o => values[o] is not null && (o == i || column.Layer == MoodLayer.Zone && columns[o].Layer == MoodLayer.Zone && columns[o].Priority == column.Priority)).ToArray();
                    float open = 1.0f;
                    foreach (int member in group)
                        open *= 1.0f - columns[member].Weight;
                    bool counts = fades || values[i] is not null && (!row.IsChoice || 1.0f - open >= 0.5f && columns[i].Weight >= group.Max(o => columns[o].Weight));
                    Color32 color = counts && !covered ? Style.Color(StyleColor.Text) : new Color32(105, 105, 105, 255);
                    float x = NameWidth + i * ColumnWidth;
                    if (fades)
                    {
                        float[]? old = Own(looks[^2].Mood, 0, row) ?? values[0], next = values[i] ?? values[0];
                        float arrow = Value(draw, x, y, ColumnWidth * 0.5f - 6.0f, row, old, color);
                        Cell(draw, arrow, y, 20.0f, ">", color);
                        Value(draw, arrow + 16.0f, y, x + ColumnWidth - arrow - 16.0f, row, next, color);
                    }
                    else
                        Value(draw, x, y, ColumnWidth, row, values[i], color);
                    bool first = i == 0 || column.Layer != MoodLayer.Zone || columns[i - 1].Layer != MoodLayer.Zone || columns[i - 1].Priority != column.Priority;
                    if (first && (fades || group.Length > 0 && 1.0f - open >= (row.IsChoice ? 0.5f : 0.999f)))
                        covered = true;
                }
                Value(draw, result, y, ColumnWidth, row, ResultOf(row), _resultTile, true);
            }
        }

        // Returns where the text ends.
        private static float Value(Painter draw, float x, float y, float width, in Row row, float[]? value, Color32 color, bool isResult = false)
        {
            if (value is null)
                return isResult && row.Type == Moods.ReverbSection ? Cell(draw, x, y, width, "None", color) : x + 8.0f;
            if (row.Data?.Type == RenderSettingType.Color && value.Length >= 3)
            {
                static byte Byte(float v) => (byte)Math.Clamp(MathF.Round(v * 255.0f), 0.0f, 255.0f);
                draw.RectFilled(Rect.FromXYWH(x + 8.0f, y + 4.0f, 12.0f, 12.0f), new Color32(Byte(value[0]), Byte(value[1]), Byte(value[2]), 255), 2.0f);
                string hex = $"#{Byte(value[0]):X2}{Byte(value[1]):X2}{Byte(value[2]):X2}";
                return width < 80.0f ? x + 24.0f : Cell(draw, x + 18.0f, y, width - 18.0f, hex, color);
            }
            string text = row.Data?.Type == RenderSettingType.Bool ? value[0] != 0.0f ? "On" : "Off"
                : row.Data?.Name == PipelineAsset.TonemapSetting ? _tonemapNames[Math.Clamp((int)MathF.Round(value[0]), 0, _tonemapNames.Length - 1)]
                : string.Join(", ", value.Take(row.Data is { } data ? Math.Clamp((int)(data.Size / 4), 1, 4) : 1).Select(v => v.ToString("0.###", CultureInfo.InvariantCulture))) + (row.Setting == "Decay" && row.Type == Moods.ReverbSection ? " s" : string.Empty);
            return Cell(draw, x, y, width, text, color);
        }

        private static float Cell(Painter draw, float x, float y, float width, string text, Color32 color)
        {
            Vector2 size = Gui.MeasureText(text);
            draw.PushClip(Rect.FromXYWH(x, y, width - 2.0f, ValueRow));
            draw.Text(new Vector2(x + 8.0f, MathF.Round(y + (ValueRow - size.y) * 0.5f)), color, text);
            draw.PopClip();
            return x + 12.0f + size.x;
        }

        internal string? NodeNamed(string title) => _graph.Nodes.Find(n => n.Title == title)?.Id;

        // One line for the test hook.
        internal string Describe()
        {
            string nodes = string.Join(" | ", _graph.Nodes.Select(n => n.Title + (n.Summary.Length > 0 ? $" ({n.Summary})" : string.Empty) + (n.Badge is { } badge ? $" [{badge.Text}]" : string.Empty)));
            string values = string.Join(", ", Rows().Where(r => r.Setting is "Exposure" or "FogDensity" or "Wet" or "Decay").Select(r => $"{r.Label} {(ResultOf(r) is { } v ? v[0].ToString("0.###", CultureInfo.InvariantCulture) : "None")}"));
            return $"{(MoodMap.IsGame ? "Game" : "Scene")} view, {nodes}. Result: {values}. Selected {string.Join(",", _graph.SelectedNodes)}";
        }
    }
}
