// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using System.Text;
using xg;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The Frame panel's CPU view: how long each step of the main thread's frame takes (FrameTimings), in a collapsible
    // group per stage. The timings are on only while this view is drawn.
    internal sealed class FrameTimesView
    {
        private const float RowHeight = 22.0f;
        private const float NumberWidth = 76.0f;
        private const float CountWidth = 80.0f;
        private const long ReadMilliseconds = 200;
        private const double Smallest = 0.005;

        private readonly record struct Row(FrameTime Time, bool Rest, int Steps);

        private static int _drawnFrame = -1;
        private static int _spansFrame = -1;
        private static int _frame;
        private static bool _recording;

        private readonly List<FrameTime> _times = new();
        private readonly List<Row> _rows = new();
        private Dictionary<uint, string> _modules = new();
        private ListState _list;
        private long _readAt;
        private double _largest;
        private double _total;

        public HashSet<string> Folded { get; } = new(StringComparer.Ordinal);

        // Every editor frame: switches the timings off once the view is no longer drawn.
        public static void Tick(int frame)
        {
            _frame = frame;
            if (_spansFrame >= 0 && frame - _spansFrame > 2)
            {
                _spansFrame = -1;
                FrameTimings.SetSpansOn(false);
            }
            if (_drawnFrame >= 0 && !_recording && frame - _drawnFrame > 2)
            {
                _drawnFrame = -1;
                FrameTimings.On = false;
            }
        }

        // The timings stay on while something that shows them calls this every frame. spans: also when and on which thread
        // each step runs.
        public static void KeepOn(bool spans = false)
        {
            if (spans)
            {
                if (_spansFrame < 0)
                    FrameTimings.SetSpansOn(true);
                _spansFrame = _frame;
            }
            if (_drawnFrame < 0)
                FrameTimings.On = true;
            _drawnFrame = _frame;
        }

        public void Draw(bool live)
        {
            if (live)
            {
                KeepOn();
                if (Environment.TickCount64 - _readAt >= ReadMilliseconds)
                {
                    _readAt = Environment.TickCount64;
                    FrameTimings.Read(_times);
                    _modules = Modules();
                    Rebuild();
                }
            }
            if (_rows.Count == 0)
            {
                Gui.Space(8.0f);
                Gui.Label(live ? "   Measuring the first frames..." : "   Paused before the first measurement.");
                return;
            }
            DrawColumns();
            DrawRows(Gui.AvailableSize);
        }

        private void Rebuild()
        {
            _rows.Clear();
            _largest = 0.0;
            _total = 0.0;
            foreach (FrameTime stage in _times.Where(t => t.Kind == FrameTimeKind.Stage))
            {
                List<FrameTime> steps = _times.Where(t => t.Stage == stage.Id && t.AverageMs >= Smallest).ToList();
                double rest = Math.Max(stage.AverageMs - steps.Sum(t => t.AverageMs), 0.0);
                _total += stage.AverageMs;
                _largest = Math.Max(_largest, steps.Count == 0 ? stage.AverageMs : Math.Max(steps.Max(t => t.AverageMs), rest));
                _rows.Add(new Row(stage, false, steps.Count));
                if (Folded.Contains(stage.Name))
                    continue;
                foreach (FrameTime step in steps)
                    _rows.Add(new Row(step, false, 0));
                if (steps.Count > 0 && rest >= Smallest)
                    _rows.Add(new Row(stage with { AverageMs = rest }, true, 0));
            }
        }

        private static Dictionary<uint, string> Modules()
        {
            Dictionary<uint, string> modules = new();
            foreach (ScriptModuleInfo info in ScriptModules.Snapshot())
                modules[info.ModuleId] = info.Id;
            return modules;
        }

        private void Toggle(string stage)
        {
            if (!Folded.Remove(stage))
                Folded.Add(stage);
            Rebuild();
        }

        private void DrawColumns()
        {
            float width = MathF.Max(Gui.AvailableSize.x, 120.0f);
            using var canvas = Gui.Canvas("##times_columns", new Vector2(width, RowHeight + 4.0f));
            Painter draw = canvas.Draw;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, RowHeight + 4.0f), Style.Color(StyleColor.ToolbarBg));
            float textY = (RowHeight + 4.0f - Gui.MeasureText("A").y) * 0.5f;
            Color32 dim = Style.Color(StyleColor.TextDim);
            draw.Text(new Vector2(22.0f, textY), Style.Color(StyleColor.Text), $"Main thread: {FramePanel.Ms((float)_total)}");
            const float ResetWidth = 60.0f;
            Right(draw, "Average", width - 8.0f - NumberWidth, textY, dim);
            Right(draw, "Highest", width - 8.0f, textY, dim);
            if (width > 460.0f)
            {
                Right(draw, "Count", width - 8.0f - NumberWidth * 2.0f, textY, dim);
                if (ToggleButton.Draw(draw, "##times_reset", Rect.FromXYWH(width - 8.0f - NumberWidth * 2.0f - CountWidth - ResetWidth, 2.0f, ResetWidth, RowHeight), Icon.Undo, null,
                    "Reset", null, "Start the highest times again", false, true, ToggleDot.None).Clicked())
                    FrameTimings.Reset();
            }
        }

        private void DrawRows(Vector2 size)
        {
            _list.Count = _rows.Count;
            _list.RowHeight = RowHeight;
            _list.Flags = ListFlags.NoStripes;
            string? toggled = null;
            using (ListScope list = Gui.List("##frame_times", ref _list, size))
            {
                if (!list.IsOpen)
                    return;
                float width = MathF.Max(Gui.AvailableSize.x, 1.0f);
                float textY = (RowHeight - Gui.MeasureText("A").y) * 0.5f;
                for (int i = _list.First; i < _list.Last && i < _rows.Count; ++i)
                {
                    Row row = _rows[i];
                    using ListRowScope scope = Gui.ListRow(i, false);
                    if (row.Time.Kind == FrameTimeKind.Stage && !row.Rest)
                    {
                        if (scope.Clicked && row.Steps > 0)
                            toggled = row.Time.Name;
                        FramePanel.DrawSectionHeader(scope.Draw, width, textY, row.Time.Name, row.Steps > 0 && Folded.Contains(row.Time.Name),
                            FramePanel.Ms((float)row.Time.AverageMs));
                        Gui.Tooltip(StageTooltip(row.Time.Name));
                        continue;
                    }
                    DrawStep(scope.Draw, row, width, textY, i % 2 == 1);
                }
            }
            if (toggled is not null)
                Toggle(toggled);
        }

        private void DrawStep(Painter draw, in Row row, float width, float textY, bool stripe)
        {
            FrameTime time = row.Time;
            if (stripe)
                draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, RowHeight), new Color32(255, 255, 255, 5));
            Color32 color = row.Rest ? Style.Color(StyleColor.TextDim) : time.Kind == FrameTimeKind.System ? FramePanel.EngineColor : FramePanel.FeatureColor;
            Color32 dim = Style.Color(StyleColor.TextDim);
            draw.CircleFilled(new Vector2(18.0f, RowHeight * 0.5f), 3.5f, color);

            bool counts = width > 460.0f;
            float right = width - 8.0f - NumberWidth * 2.0f - (counts ? CountWidth : 0.0f);
            float left = MathF.Max(right - MathF.Max(width * 0.22f, 50.0f), 150.0f);
            string name = row.Rest ? "Other" : time.Name;
            draw.Text(new Vector2(28.0f, textY), row.Rest ? dim : Style.Color(StyleColor.Text), FramePanel.Fit(name, left - 36.0f));
            float moduleX = 38.0f + Gui.MeasureText(name).x;
            if (!row.Rest && moduleX + 20.0f < left && _modules.TryGetValue(time.ModuleId, out string? module) && time.ModuleId != 0)
                draw.Text(new Vector2(moduleX, textY), dim, FramePanel.Fit(module, left - 8.0f - moduleX));
            if (right > left + 8.0f)
            {
                draw.RectFilled(Rect.FromXYWH(left, 7.0f, right - left, RowHeight - 14.0f), new Color32(255, 255, 255, 10), 2.0f);
                if (_largest > 0.0)
                    draw.RectFilled(Rect.FromXYWH(left, 7.0f, MathF.Max((right - left) * (float)(time.AverageMs / _largest), 1.0f), RowHeight - 14.0f), color, 2.0f);
            }
            using (Gui.Font(FontStyle.Mono))
            {
                Right(draw, FramePanel.Ms((float)time.AverageMs), width - 8.0f - NumberWidth, textY, Style.Color(StyleColor.Text));
                if (!row.Rest)
                    Right(draw, FramePanel.Ms((float)time.MaxMs), width - 8.0f, textY, dim);
                if (counts && time.Count > 0 && !row.Rest)
                    Right(draw, time.Count.ToString("N0", CultureInfo.InvariantCulture), width - 8.0f - NumberWidth * 2.0f, textY, dim);
            }
            Gui.Tooltip(row.Rest ? "The rest of this stage: steps under 0.005 ms and work that isn't measured on its own" : time.Kind switch
            {
                FrameTimeKind.Update => "Every component of this type, one after another",
                FrameTimeKind.FixedUpdate => "Every component of this type, summed over the frame's fixed steps",
                FrameTimeKind.DataUpdate => "This data update with its recorded commands; from 2,048 elements on it runs on the workers",
                _ => "An engine system",
            });
        }

        private static string StageTooltip(string stage) => stage switch
        {
            "Modules" => "The script modules' own updates, the editor's interface included",
            "Render" => "Recording and presenting the frame, with any wait for the display",
            _ => "The whole stage",
        };

        private static void Right(Painter draw, string text, float x, float y, Color32 color) =>
            draw.Text(new Vector2(x - Gui.MeasureText(text).x, y), color, text);

        // Test hook: measures from one frame to another and logs each step's mean time.
        public static void Record(int frame, int from, int to)
        {
            if (frame == from)
            {
                _recording = true;
                FrameTimings.On = true;
            }
            else if (frame == from + 2)
                FrameTimings.Reset();
            else if (frame == to)
            {
                List<FrameTime> times = new();
                FrameTimings.Read(times);
                double frames = Math.Max(FrameTimings.Frames, 1);
                Dictionary<uint, string> modules = Modules();
                Debug.Log($"[Debug] Frame times over {frames} frames, {Environment.ProcessorCount} processors:");
                foreach (FrameTime stage in times.Where(t => t.Kind == FrameTimeKind.Stage))
                {
                    StringBuilder text = new();
                    text.Append(CultureInfo.InvariantCulture, $"[Debug]   {stage.Name}: {stage.TotalMs / frames:0.0000} ms (highest {stage.MaxMs:0.00})");
                    foreach (FrameTime step in times.Where(t => t.Stage == stage.Id && t.TotalMs > 0.0))
                        text.Append(CultureInfo.InvariantCulture, $"\n    {step.Kind} {step.Name}{(step.ModuleId != 0 && modules.TryGetValue(step.ModuleId, out string? module) ? $" ({module})" : string.Empty)}: {step.TotalMs / frames:0.0000} ms, count {step.Count} (highest {step.MaxMs:0.00})");
                    Debug.Log(text.ToString());
                }
                _recording = false;
                _drawnFrame = 0;
            }
        }
    }
}
