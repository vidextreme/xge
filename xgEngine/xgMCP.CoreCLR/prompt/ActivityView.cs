// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;
using xg.mcp;
using xgEditor.CoreCLR;

namespace xgMCP.CoreCLR
{
    // The Activity tab: a filter row, the calls and the selected call's arguments and result.
    internal sealed class ActivityView
    {
        private const float RowHeight = 24.0f;
        private const float StripeWidth = 3.0f;
        private const float ButtonHeight = 22.0f;
        private const float Padding = 6.0f;
        private const float MinPane = 60.0f;
        private const float SplitterHeight = 6.0f;
        private const float ChipWidth = 340.0f;
        private const float TimeWidth = 260.0f;

        private static readonly string[] _filterLabels = ["All", "This Panel", "External"];
        private static readonly string[] _filterTips = ["Every call", "Calls made from this panel", "Calls made by other connected clients"];
        private static readonly Icon[] _filterIcons = [Icon.Cards, Icon.Message, Icon.Globe];
        private static readonly Color32 _green = new(106, 154, 72, 255);
        private static readonly Color32 _amber = new(214, 170, 60, 255);
        private static readonly Color32 _red = new(196, 74, 74, 255);
        private static readonly Color32 _grey = new(110, 110, 110, 255);

        private readonly List<ActivityEntry> _rows = new();
        private ListState _list;
        private ActivityFilter _filter;
        private ActivityEntry? _selected;
        private float _detailHeight = 180.0f;
        private int _version = -1;
        private bool _follow = true;
        private string _detail = string.Empty;
        private int _detailVersion = -1;
#if DEBUG
        private string? _test = Environment.GetEnvironmentVariable("XG_UI_TEST_PROMPT");
#endif

        public JsonObject SaveState() => new() { ["filter"] = _filter.ToString(), ["detailHeight"] = MathF.Round(_detailHeight) };

        public void LoadState(JsonObject state)
        {
            _filter = Enum.TryParse(LayoutState.Text(state, "filter"), out ActivityFilter filter) && Enum.IsDefined(filter) ? filter : ActivityFilter.All;
            _detailHeight = MathF.Max(LayoutState.Number(state, "detailHeight", _detailHeight), MinPane);
            _version = -1;
        }

        public void OnGUI(ActivityLog log)
        {
            bool changed = log.Version != _version;
            if (changed)
                Rebuild(log);
            RunTest(log);
            DrawBar(log);
            Vector2 available = Gui.AvailableSize;
            if (_rows.Count == 0)
            {
                DrawEmpty(available);
                return;
            }
            float most = MathF.Max(MinPane, available.y - MinPane - SplitterHeight);
            _detailHeight = Math.Clamp(_detailHeight, MinPane, most);
            float detail = _selected is null ? 0.0f : _detailHeight + SplitterHeight;
            DrawList(changed, MathF.Max(available.y - detail, RowHeight));
            if (_selected is not { } entry)
                return;
            Gui.Splitter("##activity_split", ref _detailHeight, MinPane, most);
            DrawDetail(log, entry);
        }

        private void Rebuild(ActivityLog log)
        {
            _version = log.Version;
            _rows.Clear();
            _rows.AddRange(log.Entries.Where(e => ActivityLog.Matches(e, _filter)));
            if (_selected is not null && !_rows.Contains(_selected))
                _selected = null;
        }

        private void DrawBar(ActivityLog log)
        {
            float width = Gui.AvailableSize.x;
            using CanvasScope canvas = Gui.Canvas("##activity_bar", new Vector2(width, ButtonHeight + 8.0f));
            Painter draw = canvas.Draw;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, ButtonHeight + 8.0f), Style.Color(StyleColor.HeaderBg));
            float labelled = _filterLabels.Sum(l => ToggleButton.Measure(l, null, false)) + 8.0f;
            bool icons = labelled + 40.0f > width;
            float x = Padding;
            for (int i = 0; i < _filterLabels.Length; i++)
            {
                float w = icons ? 28.0f : ToggleButton.Measure(_filterLabels[i], null, false);
                Result hit = ToggleButton.Draw(draw, "##activity_filter" + i, Rect.FromXYWH(x, 4.0f, w, ButtonHeight), _filterIcons[i], null,
                    icons ? null : _filterLabels[i], null, _filterTips[i], (int)_filter == i, true, ToggleDot.None);
                if (hit.Clicked())
                {
                    _filter = (ActivityFilter)i;
                    Rebuild(log);
                    _follow = true;
                }
                x += w + 4.0f;
            }
            if (ToggleButton.Draw(draw, "##activity_clear", Rect.FromXYWH(width - 28.0f - Padding, 4.0f, 28.0f, ButtonHeight), Icon.Trash, null, null, null,
                "Clear the calls that ended", false, log.Entries.Any(e => e.Ended), ToggleDot.None).Clicked())
            {
                log.Clear();
                Rebuild(log);
            }
        }

        private void DrawEmpty(Vector2 size)
        {
            string text = _filter switch
            {
                ActivityFilter.Panel => "No calls from this panel yet.",
                ActivityFilter.External => "No calls from other clients yet.",
                _ => "No calls yet.",
            };
            using CanvasScope canvas = Gui.Canvas("##activity_empty", new Vector2(size.x, MathF.Max(size.y, RowHeight)));
            Vector2 measure = Gui.MeasureText(text);
            canvas.Draw.Text(new Vector2(MathF.Max(MathF.Round((size.x - measure.x) * 0.5f), Padding), 16.0f), Style.Color(StyleColor.TextDim), text);
        }

        private void DrawList(bool changed, float height)
        {
            bool scroll = _follow && changed;
            _list.Count = _rows.Count;
            _list.RowHeight = RowHeight;
            _list.Flags = ListFlags.NoStripes | (scroll ? ListFlags.ScrollToBottom : ListFlags.None);
            using ListScope list = Gui.List("##activity_list", ref _list, new Vector2(0.0f, height));
            if (!list.IsOpen)
                return;
            if (!scroll)
                _follow = _list.AtBottom;
            float width = MathF.Max(Gui.AvailableSize.x, 1.0f);
            float textY = MathF.Round((RowHeight - Gui.MeasureText("A").y) * 0.5f);
            for (int i = _list.First; i < _list.Last && i < _rows.Count; i++)
            {
                ActivityEntry entry = _rows[i];
                using ListRowScope row = Gui.ListRow(i, false);
                if (row.Clicked)
                    _selected = _selected == entry ? null : entry;
                DrawRow(row.Draw, entry, width, textY, (row.Interaction & Result.Hovered) != 0);
            }
        }

        private void DrawRow(Painter draw, ActivityEntry entry, float width, float textY, bool hovered)
        {
            bool selected = entry == _selected;
            Color32 color = ColorOf(entry.State);
            Color32 text = Style.Color(selected ? StyleColor.TextSelected : StyleColor.Text);
            Color32 dim = Style.Color(StyleColor.TextDim);
            Rect full = Rect.FromXYWH(0.0f, 0.0f, width, RowHeight);
            if (selected)
                draw.RectFilled(full, Alpha(Style.Color(StyleColor.Selection), 150));
            else if (entry.State == ActivityState.Waiting)
                draw.RectFilled(full, Alpha(_amber, 28));
            else if (hovered)
                draw.RectFilled(full, new Color32(255, 255, 255, 8));
            draw.Line(new Vector2(0.0f, RowHeight - 0.5f), new Vector2(width, RowHeight - 0.5f), Style.Color(StyleColor.SegmentBg));
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, StripeWidth, RowHeight), color);

            float x = StripeWidth + 6.0f;
            if (width >= TimeWidth)
                using (Gui.Font(FontStyle.Mono))
                {
                    string time = entry.Time.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                    draw.Text(new Vector2(x, textY), dim, time);
                    x += Gui.MeasureText(time).x + 8.0f;
                }
            using (Gui.Font(FontStyle.Bold))
            {
                string tool = Fit(entry.Tool, width - x - Padding);
                draw.Text(new Vector2(x, textY), text, tool);
                x += Gui.MeasureText(tool).x + 8.0f;
            }
            float right = width - Padding;
            if (entry.State != ActivityState.Done)
            {
                string state = Label(entry);
                float w = Gui.MeasureText(state).x;
                if (right - w > x)
                {
                    draw.Text(new Vector2(right - w, textY), color, state);
                    right -= w + 8.0f;
                }
            }
            if (width >= ChipWidth)
            {
                string caller = Fit(entry.Caller, 110.0f);
                float w = Gui.MeasureText(caller).x + 12.0f;
                if (right - w > x)
                {
                    draw.RectFilled(Rect.FromXYWH(right - w, 4.0f, w, RowHeight - 8.0f), new Color32(255, 255, 255, 18), 8.0f);
                    draw.Text(new Vector2(right - w + 6.0f, textY), dim, caller);
                    right -= w + 8.0f;
                }
            }
            draw.Text(new Vector2(x, textY), dim, Fit(entry.Summary, right - x));
        }

        private void DrawDetail(ActivityLog log, ActivityEntry entry)
        {
            if (_detailVersion != HashCode.Combine(entry.Call, log.Version))
            {
                _detailVersion = HashCode.Combine(entry.Call, log.Version);
                string image = entry.ImageBytes > 0 ? $"\n\nImage: PNG, {entry.ImageBytes} bytes" : string.Empty;
                string arguments = entry.Arguments.Length > 0 ? $"Arguments\n{entry.Arguments}" : "No arguments";
                _detail = entry.Ended ? $"{arguments}\n\nResult\n{entry.Result}{image}" : arguments;
            }
            float width = MathF.Max(Gui.AvailableSize.x, 60.0f);
            float used = RowHeight;
            using (CanvasScope header = Gui.Canvas("##activity_header", new Vector2(width, RowHeight)))
            {
                Painter draw = header.Draw;
                draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, RowHeight), Style.Color(StyleColor.PanelHeaderBg));
                draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, StripeWidth, RowHeight), ColorOf(entry.State));
                float textY = MathF.Round((RowHeight - Gui.MeasureText("A").y) * 0.5f);
                string time = entry.Milliseconds >= 0.0 ? $", {Duration(entry.Milliseconds)}" : string.Empty;
                draw.Text(new Vector2(StripeWidth + 6.0f, textY), Style.Color(StyleColor.Text), Fit($"{Label(entry)}{time} · {entry.Caller}", width - 44.0f));
                if (Gui.IconButton("##activity_copy", Icon.File, new Vector2(width - 22.0f, 3.0f), 18.0f, Style.Color(StyleColor.Icon)))
                    Gui.SetClipboard($"{entry.Tool}\n{_detail}");
                Gui.Tooltip("Copy the call");
            }
            List<(string Label, Icon Icon, Action Select)> targets = entry.Targets.Select(Resolve).OfType<(string, Icon, Action)>().ToList();
            if (targets.Count > 0)
            {
                using (CanvasScope bar = Gui.Canvas("##activity_targets", new Vector2(width, ButtonHeight + 8.0f)))
                {
                    float x = Padding;
                    for (int i = 0; i < targets.Count; i++)
                    {
                        string label = Fit(targets[i].Label, 140.0f);
                        float w = ToggleButton.Measure(label, null, false);
                        if (x + w > width - Padding && i > 0)
                            break;
                        if (ToggleButton.Draw(bar.Draw, "##activity_target" + i, Rect.FromXYWH(x, 4.0f, MathF.Min(w, width - Padding * 2.0f), ButtonHeight), targets[i].Icon, null, label, null,
                            "Select " + targets[i].Label, false, true, ToggleDot.None).Clicked())
                            targets[i].Select();
                        x += w + 4.0f;
                    }
                }
                used += ButtonHeight + 8.0f;
            }
            using (Gui.Font(FontStyle.Mono))
                Gui.TextArea("##activity_detail", _detail, new Vector2(0.0f, MathF.Max(_detailHeight - used, 20.0f)));
        }

        // An actor or asset the call names, when it still exists.
        private static (string, Icon, Action)? Resolve(string target)
        {
            if (target.StartsWith("Assets/", StringComparison.Ordinal))
                return ProjectService.Assets?.GuidOf(target) is null ? null
                    : (Path.GetFileNameWithoutExtension(target), Icon.File, () => Selection.Set(new AssetRef(target)));
            try
            {
                ActorID actor = SceneReadCommands.Resolve(target);
                return (ActorTree.GetName(actor), Icon.Actor, () => Selection.Set(actor));
            }
            catch (MCPException)
            {
                return null;
            }
        }

        private static Color32 ColorOf(ActivityState state) => state switch
        {
            ActivityState.Done => _green,
            ActivityState.Waiting => _amber,
            ActivityState.Running => Style.Color(StyleColor.Accent),
            ActivityState.Canceled => _grey,
            _ => _red,
        };

        private static string Label(ActivityEntry entry) => entry.State switch
        {
            ActivityState.Waiting => $"Waiting {Left(entry.Deadline)}",
            ActivityState.NotAllowed => "Not allowed",
            ActivityState.TimedOut => "Timed out",
            ActivityState state => state.ToString(),
        };

        private static string Left(DateTime deadline)
        {
            int seconds = Math.Max((int)Math.Ceiling((deadline - DateTime.UtcNow).TotalSeconds), 0);
            return $"{seconds / 60}:{seconds % 60:00}";
        }

        private static string Duration(double milliseconds) => milliseconds < 1.0 ? "under 1 ms"
            : milliseconds < 1000.0 ? $"{milliseconds.ToString("0", CultureInfo.InvariantCulture)} ms"
            : $"{(milliseconds / 1000.0).ToString("0.0", CultureInfo.InvariantCulture)} s";

        private static Color32 Alpha(Color32 color, byte alpha) => new(color.r, color.g, color.b, alpha);

        private static string Fit(string text, float width)
        {
            if (width <= 0.0f)
                return string.Empty;
            if (Gui.MeasureText(text).x <= width)
                return text;
            int low = 0;
            int high = text.Length;
            while (low < high)
            {
                int middle = (low + high + 1) / 2;
                if (Gui.MeasureText(string.Concat(text.AsSpan(0, middle), "...")).x <= width)
                    low = middle;
                else
                    high = middle - 1;
            }
            return low == 0 ? string.Empty : string.Concat(text.AsSpan(0, low), "...");
        }

        // XG_UI_TEST_PROMPT=select=<tool>|filter=panel|external|clear (pipe-separated): applied once the tool was called.
        private void RunTest(ActivityLog log)
        {
#if DEBUG
            if (_test is null || log.Entries.Count == 0)
                return;
            string[] parts = _test.Split('|');
            string? tool = parts.FirstOrDefault(p => p.StartsWith("select=", StringComparison.Ordinal))?[7..];
            if (tool is not null && log.Entries.All(e => e.Tool != tool))
                return;
            _test = null;
            if (parts.Contains("clear"))
                log.Clear();
            _filter = parts.Contains("filter=panel") ? ActivityFilter.Panel : parts.Contains("filter=external") ? ActivityFilter.External : _filter;
            Rebuild(log);
            _selected = tool is null ? null : _rows.LastOrDefault(e => e.Tool == tool);
#endif
        }
    }
}
