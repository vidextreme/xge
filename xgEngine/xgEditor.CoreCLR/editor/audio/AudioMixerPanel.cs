// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The Audio Mixer (Center slot). Left: Tools and the tree of buses. Middle: Mixer, a strip per bus with its fader and
    // meters, over Voices, what plays on the selected bus and what went virtual. Right: the bus's settings, the project's
    // voice limit and the events on the bus.
    [PanelTool("Audio Mixer", Icon = "Audio", Unique = true, Priority = 8, Tooltip = "Mix the project's audio buses and watch its voices")]
    public sealed class AudioMixerPanel : Panel, IPanelTool, IPersistentPanel
    {
        private const float RowHeight = 20.0f;
        private const float TreeArrowOffset = 20.0f;
        private const float TreeIndent = 14.0f;
        private const float SplitterWidth = 6.0f;
        private const float ToolRow = 22.0f;
        private const float StripWidth = 112.0f;
        private const float StripHeight = 356.0f;
        private const float FaderTop = 38.0f;
        private const float FaderHeight = 210.0f;
        private const int MostListed = 256;
        private static readonly Color32 BusColor = new(85, 133, 208, 255);
        private static readonly Color32 MuteColor = new(168, 67, 58, 255);
        private static readonly Color32 SoloColor = new(214, 170, 60, 255);
        private static readonly Color32 MeterGreen = new(95, 154, 88, 255);
        private static readonly Color32 MeterRed = new(222, 92, 80, 255);
        private static readonly float[] _scale = { 6.0f, 0.0f, -6.0f, -12.0f, -24.0f, -48.0f };
        private static readonly string[] _rightTabs = { "All", "Bus Settings", "Voice Limit", "Used By" };
        private static readonly string[] _whenFull = { "Stop Oldest", "Stop Quietest", "Don't Play" };

        private sealed class BusView
        {
            public readonly TextBuffer Decibels = new(16);
            public bool Typing;
            public float Left;
            public float Right;
            public float Hold;
            public int Voices;
        }

        private readonly AudioMixerDriver _driver = AudioMixerDriver.Shared;
        private readonly Dictionary<string, BusView> _views = new(StringComparer.Ordinal);
        private readonly HashSet<string> _closed = new(StringComparer.Ordinal);
        private readonly TextBuffer _name = new(64);
        private readonly AudioVoiceInfo[] _voices = new AudioVoiceInfo[1024];
        private readonly List<AudioVoiceInfo> _shown = new();
        private ListState _busList;
        private ListState _voiceList;
        private string _selected = AudioMixer.DefaultBus;
        private string? _shownName;
        private int _voiceCount;
        private int _heard;
        private int _virtual;
        private bool _playingOnly;
        private int _rightTab;
        private long _lastMeter;
        private Action? _after;
        private static int _hookFrame;

        public override string Title => "Audio Mixer";
        public override string? MenuPath => "General/Audio Mixer";
        public override DockSlot Slot => DockSlot.Center;
        public override Icon PanelIcon => Icon.Audio;
        public override PanelFlags Flags => PanelFlags.NoPadding | PanelFlags.NoScrollbar;

        public int InstanceIndex { get; set; }
        public float LeftWidth { get; set; } = 270.0f;
        public float RightWidth { get; set; } = 300.0f;

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.Usable;

        public static AudioMixerPanel Open(string? bus = null)
        {
            bool wasOpen = ImUI.RegisteredPanels.OfType<AudioMixerPanel>().Any(p => p.IsOpen);
            AudioMixerPanel panel = Open<AudioMixerPanel>();
            if (!wasOpen)
                panel.Dock();
            if (bus is not null)
                panel._selected = bus;
            panel.Focus();
            return panel;
        }

        public JsonObject? SaveState() => new()
        {
            ["selected"] = _selected,
            ["leftWidth"] = LeftWidth,
            ["rightWidth"] = RightWidth,
            ["playingOnly"] = _playingOnly,
        };

        public void LoadState(JsonObject state)
        {
            LeftWidth = LayoutState.Number(state, "leftWidth", LeftWidth);
            RightWidth = LayoutState.Number(state, "rightWidth", RightWidth);
            _playingOnly = state["playingOnly"] is JsonValue p && p.TryGetValue(out bool on) && on;
            string selected = LayoutState.Text(state, "selected");
            if (selected.Length > 0)
                _selected = selected;
        }

        protected override void OnGUI()
        {
            Vector2 size = Gui.AvailableSize;
            if (size.x <= 1.0f || size.y <= 1.0f)
                return;
            if (_driver.Draft.Find(_selected) is null)
                _selected = AudioMixer.Master;
            AudioBus bus = _driver.Draft.Find(_selected)!;
            using (var top = Gui.ScrollArea("##am_header", new Vector2(0.0f, 34.0f), ScrollAreaFlags.Padded))
                if (top.IsOpen)
                {
                    Fill();
                    DrawHeader();
                }
            if ((Audio.Capabilities & AudioCaps.OwnsMixer) != 0)
            {
                using (var note = Gui.ScrollArea("##am_note", default, ScrollAreaFlags.Padded))
                    if (note.IsOpen)
                    {
                        Fill();
                        Gui.Label("The audio middleware owns the mixer. Set bus volumes, limits and priorities in its own tool.");
                        Gui.Label("This panel's settings stay saved for the built-in audio.");
                    }
                return;
            }
            ReadMeters();
            float bodyHeight = MathF.Max(Gui.AvailableSize.y, 120.0f);
            float total = Gui.AvailableSize.x;
            float left = Math.Clamp(LeftWidth, 200.0f, MathF.Max(total * 0.45f, 200.0f));
            using (Gui.Horizontal(0.0f))
            {
                using (var area = Gui.ScrollArea("##am_left", new Vector2(left, bodyHeight), ScrollAreaFlags.Padded))
                    if (area.IsOpen)
                    {
                        Fill();
                        DrawTools(bus);
                        Gui.Space(2.0f);
                        DrawBuses(bodyHeight);
                    }
                if (Gui.SplitterVertical("##am_split_left", ref left, 200.0f, MathF.Max(total * 0.45f, 200.0f)))
                    LeftWidth = left;
                float rest = total - left - SplitterWidth;
                float center = MathF.Max(rest - RightWidth - SplitterWidth, 240.0f);
                using (var area = Gui.ScrollArea("##am_center", new Vector2(center, bodyHeight), ScrollAreaFlags.Padded))
                    if (area.IsOpen)
                    {
                        Fill();
                        DrawMixer();
                        Gui.Space(2.0f);
                        DrawVoices(bodyHeight);
                    }
                if (Gui.SplitterVertical("##am_split_right", ref center, 240.0f, MathF.Max(rest - SplitterWidth - 220.0f, 240.0f)))
                    RightWidth = MathF.Max(rest - center - SplitterWidth, 220.0f);
                List<SideTab> tabs = new()
                {
                    new SideTab(_rightTabs[0], Icon.Cards),
                    new SideTab(_rightTabs[1], Icon.Settings, BusColor) { DividerBefore = true },
                    new SideTab(_rightTabs[2], Icon.Clock),
                    new SideTab(_rightTabs[3], Icon.Note),
                };
                SideTabs.Draw("##am_side", bodyHeight, TabEdge.Left, tabs, ref _rightTab);
                using (var area = Gui.ScrollArea("##am_right", new Vector2(0.0f, bodyHeight), ScrollAreaFlags.Padded))
                    if (area.IsOpen)
                    {
                        Fill();
                        DrawProperties(bus);
                    }
            }
            Action? after = _after;
            _after = null;
            after?.Invoke();
        }

        private static void Fill()
        {
            Vector2 avail = Gui.AvailableSize;
            Gui.Draw.RectFilled(new Rect(new Vector2(-6.0f, -6.0f), new Vector2(avail.x + 6.0f, 100000.0f)), Style.Color(StyleColor.ToolbarBg));
        }

        // ------------------------------------------------------------
        // Header and tools
        // ------------------------------------------------------------
        private void DrawHeader()
        {
            using (Gui.Horizontal(EditorStyle.BarGap))
            {
                using (var icon = Gui.Canvas("##icon", new Vector2(18.0f, 18.0f)))
                    icon.Draw.Icon(Icon.Audio, new Vector2(9.0f, 9.0f), 15.0f, BusColor);
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label("Audio Mixer");
                if (_driver.HasPendingChanges)
                {
                    using (var dot = Gui.Canvas("##dirty", new Vector2(12.0f, 18.0f)))
                        dot.Draw.CircleFilled(new Vector2(6.0f, 9.0f), 4.0f, Style.Color(StyleColor.IconWarning));
                    Gui.Tooltip("Unsaved changes");
                }
                using (Gui.Font(FontStyle.Mono))
                    Gui.Label("ProjectSettings/Audio.json");
                if (_driver.Error is { } error)
                {
                    using (var warn = Gui.Canvas("##broken", new Vector2(16.0f, 18.0f)))
                        warn.Draw.Icon(Icon.Warning, new Vector2(8.0f, 9.0f), 13.0f, Style.Color(StyleColor.IconWarning));
                    Gui.Tooltip($"Audio.json can't be read, so it's left as it is: {error}");
                }
                Gui.FlexibleSpace();
                string soloed = string.Join(", ", _driver.Soloed);
                if (soloed.Length == 0)
                    return;
                string chip = "Solo: " + soloed;
                float w = Gui.MeasureText(chip).x + 14.0f;
                using (var c = Gui.Canvas("##solo", new Vector2(w, 18.0f)))
                {
                    c.Draw.RectFilled(Rect.FromXYWH(0.0f, 1.0f, w, 16.0f), new Color32(110, 84, 30, 255), 8.0f);
                    c.Draw.Text(new Vector2(7.0f, 9.0f - Gui.MeasureText(chip).y * 0.5f), new Color32(240, 200, 120, 255), chip);
                }
                Gui.Tooltip("Only these buses are heard, in the editor only");
                float clearWidth = ToggleButton.Measure("Clear Solo", null, false);
                using var clear = Gui.Canvas("##clear", new Vector2(clearWidth, 20.0f));
                if (ToggleButton.Draw(clear.Draw, "##clear_solo", Rect.FromXYWH(0.0f, 0.0f, clearWidth, 20.0f), Icon.None, null, "Clear Solo", null,
                    "Hear every bus again", false, true, ToggleDot.None).Clicked())
                    ClearSolo();
            }
        }

        private void DrawTools(AudioBus bus)
        {
            using var card = Gui.Card("##am_tools", "Tools", Icon.Settings, null, Style.Color(StyleColor.Icon));
            bool dirty = _driver.HasPendingChanges;
            bool builtIn = AudioProjectSettings.IsBuiltIn(bus.Name);
            float width = MathF.Max(Gui.AvailableSize.x, 120.0f);
            float half = width * 0.5f;
            float step = ToolRow + 2.0f;
            using var canvas = Gui.Canvas("##am_tool_buttons", new Vector2(width, step * 4.0f));
            Painter draw = canvas.Draw;
            if (ToggleButton.Draw(draw, "##save", Rect.FromXYWH(1.0f, 0.0f, half - 2.0f, ToolRow), Icon.Save, null, "Save", null,
                dirty ? "Write ProjectSettings/Audio.json" : "No unsaved changes", false, dirty, dirty ? ToggleDot.Accent : ToggleDot.None).Clicked())
                _after = Save;
            if (ToggleButton.Draw(draw, "##revert", Rect.FromXYWH(half + 1.0f, 0.0f, half - 2.0f, ToolRow), Icon.Undo, null, "Revert", null,
                "Drop the unsaved changes", false, dirty, ToggleDot.None).Clicked())
                _after = _driver.Revert;
            if (ToggleButton.Draw(draw, "##create", Rect.FromXYWH(1.0f, step, width - 2.0f, ToolRow), Icon.Plus, null, "Create Bus", null,
                "A new bus; asks for its name and output", false, true, ToggleDot.None).Clicked())
                PromptCreate();
            if (ToggleButton.Draw(draw, "##remove", Rect.FromXYWH(1.0f, step * 2.0f, width - 2.0f, ToolRow), Icon.Trash, null, "Remove Bus", null,
                builtIn ? $"{bus.Name} is built in" : "Its events play into its output instead", false, !builtIn, ToggleDot.None).Clicked())
                ConfirmRemove(bus);
            if (ToggleButton.Draw(draw, "##reset", Rect.FromXYWH(1.0f, step * 3.0f, width - 2.0f, ToolRow), Icon.Undo, null, "Reset Volumes", null,
                "Set every bus to 0 dB", false, _driver.Draft.Buses.Any(b => b.Volume != 1.0f), ToggleDot.None).Clicked())
                Edit(() =>
                {
                    foreach (AudioBus b in _driver.Draft.Buses)
                        b.Volume = 1.0f;
                });
        }

        private void Save()
        {
            if (_driver.Save() is { } error)
                Debug.LogWarning($"[AudioMixer] Not saved: {error}");
        }

        private void Edit(Action change)
        {
            change();
            _driver.Changed();
        }

        private void ClearSolo() => Edit(() =>
        {
            foreach (AudioBus b in _driver.Draft.Buses)
                b.Solo = false;
        });

        private void PromptCreate()
        {
            AudioProjectSettings draft = _driver.Draft;
            string[] outputs = draft.Tree().Select(t => t.Bus.Name).ToArray();
            int output = Math.Max(Array.IndexOf(outputs, _selected), 0);
            CreateDialog.Open(new CreateRequest
            {
                Title = "Create Bus",
                Context = "A mixer bus; its output's volume, mute and limit apply to it too",
                Name = CreateDialog.FreeName("New Bus", n => draft.NameProblem(n) is not null),
                DrawPreview = (draw, rect) => draw.Icon(Icon.Audio, rect.Center, 28.0f, BusColor),
                Validate = n => _driver.Draft.NameProblem(n),
                DrawExtra = () => Gui.Combo("Output", ref output, outputs),
                Commit = n =>
                {
                    if (_driver.Draft.Create(n, outputs[output]) is { } problem)
                        return problem;
                    _driver.Changed();
                    _closed.Remove(outputs[output]);
                    _selected = n;
                    return null;
                },
            });
        }

        private void ConfirmRemove(AudioBus bus)
        {
            int events = _driver.UsersOf(bus.Name).Count();
            string children = string.Join(", ", _driver.Draft.ChildrenOf(bus.Name).Select(b => b.Name));
            ConfirmDialog.Open(new ConfirmRequest
            {
                Title = "Remove Bus",
                Message = $"Remove {bus.Name}?",
                Detail = $"{events} event{(events == 1 ? string.Empty : "s")}{(children.Length > 0 ? " and " + children : string.Empty)} will play into {bus.Output} instead.",
                YesLabel = "Remove Bus",
                NoLabel = "Cancel",
                Confirm = () => Remove(bus),
            });
        }

        private void Remove(AudioBus bus)
        {
            string output = bus.Output;
            if (_driver.Draft.Remove(bus.Name) is { } error)
            {
                Debug.LogWarning($"[AudioMixer] {error}");
                return;
            }
            _driver.Changed();
            _selected = output;
        }

        // ------------------------------------------------------------
        // Buses tree
        // ------------------------------------------------------------
        private void DrawBuses(float bodyHeight)
        {
            using var card = Gui.Card("##am_buses", "Buses", Icon.Audio, null, BusColor);
            List<(AudioBus Bus, int Depth)> rows = _driver.Draft.Tree(_closed);
            _busList.Count = rows.Count;
            _busList.RowHeight = RowHeight;
            using (ListScope list = Gui.List("##am_rows", ref _busList, new Vector2(0.0f, MathF.Max(bodyHeight - 216.0f, 6 * RowHeight))))
            {
                if (list.IsOpen)
                    for (int i = _busList.First; i < _busList.Last && i < rows.Count; ++i)
                        DrawBusRow(i, rows[i].Bus, rows[i].Depth);
            }
            using (var foot = Gui.Canvas("##am_count", new Vector2(MathF.Max(Gui.AvailableSize.x, 60.0f), 18.0f)))
                foot.Draw.Text(new Vector2(2.0f, 2.0f), Style.Color(StyleColor.TextDim), $"{_driver.Draft.Buses.Count} buses");
        }

        private void DrawBusRow(int index, AudioBus bus, int depth)
        {
            bool master = bus.Name == AudioMixer.Master;
            bool selected = bus.Name == _selected;
            bool expanded = !_closed.Contains(bus.Name);
            TreeRowFlags flags = (_driver.Draft.ChildrenOf(bus.Name).Any() ? TreeRowFlags.HasChildren : TreeRowFlags.None)
                | (expanded ? TreeRowFlags.Expanded : TreeRowFlags.None) | (selected ? TreeRowFlags.Selected : TreeRowFlags.None);
            using TreeRowScope scope = Gui.TreeRow(index, depth, flags);
            float width = Gui.AvailableSize.x - TreeArrowOffset - depth * TreeIndent;
            Rect solo = Rect.FromXYWH(width - 24.0f, 1.0f, 20.0f, RowHeight - 2.0f);
            Rect mute = Rect.FromXYWH(width - 46.0f, 1.0f, 20.0f, RowHeight - 2.0f);
            float mouse = Gui.MousePosition.x;
            bool onSolo = !master && mouse >= solo.min.x && mouse < solo.max.x;
            bool onMute = mouse >= mute.min.x && mouse < mute.max.x;
            if (scope.Toggled)
            {
                if (!_closed.Remove(bus.Name))
                    _closed.Add(bus.Name);
            }
            else if (scope.Clicked && onSolo)
                Edit(() => bus.Solo = !bus.Solo);
            else if (scope.Clicked && onMute)
                Edit(() => bus.Mute = !bus.Mute);
            else if (scope.Clicked)
                _selected = bus.Name;
            Painter draw = scope.Draw;
            if (selected)
                EditorStyle.SelectionBar(draw, -(TreeArrowOffset + depth * TreeIndent), RowHeight);
            float textY = MathF.Round((RowHeight - Gui.MeasureText("A").y) * 0.5f);
            draw.Icon(master ? Icon.Audio : Icon.Stack, new Vector2(8.0f, RowHeight * 0.5f), 12.0f, BusColor);
            draw.Text(new Vector2(20.0f, textY), Style.Color(Heard(bus) ? StyleColor.Text : StyleColor.TextDim), bus.Name);
            string level = AudioProjectSettings.ToDecibels(bus.Volume);
            draw.Text(new Vector2(mute.min.x - 6.0f - Gui.MeasureText(level).x, textY), Style.Color(StyleColor.TextDim), level);
            bool hovered = scope.Interaction.Hovered();
            Letter(draw, mute, "M", bus.Mute, MuteColor, Style.Color(StyleColor.TextOnAccent), hovered && onMute);
            if (!master)
                Letter(draw, solo, "S", bus.Solo, SoloColor, new Color32(29, 29, 29, 255), hovered && onSolo);
            if (hovered && (onMute || onSolo))
                Gui.Tooltip(onMute ? "Mute" : "Solo: hear only this bus. Not saved.");
        }

        private static void Letter(Painter draw, Rect rect, string letter, bool on, Color32 color, Color32 onText, bool hovered)
        {
            draw.RectFilled(rect, on ? color : Style.Color(hovered ? StyleColor.ButtonHover : StyleColor.Button), 2.0f);
            using (Gui.Font(FontStyle.Bold))
            {
                Vector2 size = Gui.MeasureText(letter);
                draw.Text(new Vector2(MathF.Round(rect.Center.x - size.x * 0.5f), MathF.Round(rect.Center.y - size.y * 0.5f)), on ? onText : Style.Color(StyleColor.Text), letter);
            }
        }

        private bool Heard(AudioBus bus)
        {
            AudioProjectSettings draft = _driver.Draft;
            return !draft.Buses.Any(b => b.Mute && draft.IsUnder(bus.Name, b.Name))
                && (!draft.Buses.Any(b => b.Solo) || draft.Buses.Any(b => b.Solo && (draft.IsUnder(bus.Name, b.Name) || draft.IsUnder(b.Name, bus.Name))));
        }

        // ------------------------------------------------------------
        // Mixer strips
        // ------------------------------------------------------------
        private void DrawMixer()
        {
            using var card = Gui.Card("##am_mixer", "Mixer", Icon.Audio, null, BusColor);
            List<(AudioBus Bus, int Depth)> strips = _driver.Draft.Tree();
            using var desk = Gui.ScrollArea("##am_desk", new Vector2(0.0f, StripHeight + 14.0f), ScrollAreaFlags.Horizontal);
            if (!desk.IsOpen)
                return;
            using (Gui.Horizontal(6.0f))
            {
                foreach ((AudioBus bus, _) in strips)
                    DrawStrip(bus);
                using var add = Gui.Canvas("##am_add", new Vector2(StripWidth, StripHeight));
                bool hovered = add.Interaction.Hovered();
                Color32 color = Style.Color(hovered ? StyleColor.Text : StyleColor.TextDim);
                Painter draw = add.Draw;
                if (hovered)
                    draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, StripWidth, StripHeight), Style.Color(StyleColor.ButtonHover), 4.0f);
                Dashed(draw, StripWidth, StripHeight, color);
                draw.Icon(Icon.Plus, new Vector2(StripWidth * 0.5f, StripHeight * 0.5f - 12.0f), 14.0f, color);
                Vector2 size = Gui.MeasureText("Create Bus");
                draw.Text(new Vector2((StripWidth - size.x) * 0.5f, StripHeight * 0.5f + 2.0f), color, "Create Bus");
                if (add.Interaction.Clicked())
                    PromptCreate();
            }
        }

        private static void Dashed(Painter draw, float width, float height, Color32 color)
        {
            for (float x = 4.0f; x < width - 4.0f; x += 8.0f)
            {
                draw.Line(new Vector2(x, 0.5f), new Vector2(x + 4.0f, 0.5f), color);
                draw.Line(new Vector2(x, height - 0.5f), new Vector2(x + 4.0f, height - 0.5f), color);
            }
            for (float y = 4.0f; y < height - 4.0f; y += 8.0f)
            {
                draw.Line(new Vector2(0.5f, y), new Vector2(0.5f, y + 4.0f), color);
                draw.Line(new Vector2(width - 0.5f, y), new Vector2(width - 0.5f, y + 4.0f), color);
            }
        }

        private void DrawStrip(AudioBus bus)
        {
            bool master = bus.Name == AudioMixer.Master;
            bool selected = bus.Name == _selected;
            BusView view = ViewOf(bus.Name);
            using var strip = Gui.ScrollArea("##strip_" + bus.Name, new Vector2(StripWidth, StripHeight), ScrollAreaFlags.NoScrollbars);
            if (!strip.IsOpen)
                return;
            Painter back = Gui.Draw;
            back.RectFilled(Rect.FromXYWH(0.0f, 0.0f, StripWidth, StripHeight), master ? new Color32(40, 40, 40, 255) : new Color32(36, 36, 36, 255), 4.0f);
            using (var canvas = Gui.Canvas("##top", new Vector2(StripWidth, FaderTop + FaderHeight + 10.0f)))
            {
                Painter draw = canvas.Draw;
                if (Gui.HitArea("##select", Rect.FromXYWH(0.0f, 0.0f, StripWidth, 26.0f)).Clicked())
                    _selected = bus.Name;
                draw.RectFilled(Rect.FromXYWH(1.0f, 1.0f, StripWidth - 2.0f, 25.0f), selected ? new Color32(46, 53, 64, 255) : new Color32(54, 54, 54, 255), 3.0f);
                byte alpha = Heard(bus) ? (byte)255 : (byte)115;
                draw.Icon(master ? Icon.Audio : Icon.Stack, new Vector2(14.0f, 13.0f), 13.0f, BusColor);
                using (Gui.Font(FontStyle.Bold))
                {
                    draw.PushClip(Rect.FromXYWH(24.0f, 0.0f, StripWidth - 30.0f, 26.0f));
                    draw.Text(new Vector2(26.0f, MathF.Round(13.0f - Gui.MeasureText("A").y * 0.5f)), Fade(Style.Color(StyleColor.Text), alpha), bus.Name);
                    draw.PopClip();
                }
                foreach (float db in _scale)
                {
                    string text = db > 0.0f ? $"+{db:0}" : $"{db:0}";
                    float y = YOf(MathF.Pow(10.0f, db / 20.0f));
                    Vector2 size = Gui.MeasureText(text);
                    draw.Text(new Vector2(44.0f - size.x, MathF.Round(y - size.y * 0.5f)), Style.Color(db == 0.0f ? StyleColor.Text : StyleColor.TextDim), text);
                    draw.Line(new Vector2(47.0f, y), new Vector2(51.0f, y), Style.Color(StyleColor.TextDim));
                }
                DrawFader(draw, bus, alpha);
                Meter(draw, 88.0f, view.Left, view.Hold, alpha);
                Meter(draw, 98.0f, view.Right, view.Hold, alpha);
            }
            using (Gui.Horizontal(4.0f))
            {
                using (var pad = Gui.Canvas("##pad", new Vector2(24.0f, 20.0f)))
                    pad.Draw.Text(new Vector2(8.0f, MathF.Round(11.0f - Gui.MeasureText("A").y * 0.5f)), Style.Color(StyleColor.TextDim), "dB");
                DrawDecibels(bus, view, StripWidth - 36.0f);
            }
            using (var foot = Gui.Canvas("##foot", new Vector2(StripWidth, 68.0f)))
            {
                Painter draw = foot.Draw;
                float w = master ? StripWidth - 14.0f : (StripWidth - 18.0f) * 0.5f;
                Rect mute = Rect.FromXYWH(7.0f, 0.0f, w, 22.0f);
                Result hit = Gui.HitArea("##mute", mute);
                Gui.Tooltip("Mute");
                Letter(draw, mute, "M", bus.Mute, MuteColor, Style.Color(StyleColor.TextOnAccent), hit.Hovered());
                if (hit.Clicked())
                    Edit(() => bus.Mute = !bus.Mute);
                if (!master)
                {
                    Rect solo = Rect.FromXYWH(11.0f + w, 0.0f, w, 22.0f);
                    hit = Gui.HitArea("##solo", solo);
                    Gui.Tooltip("Solo: hear only this bus. Not saved.");
                    Letter(draw, solo, "S", bus.Solo, SoloColor, new Color32(29, 29, 29, 255), hit.Hovered());
                    if (hit.Clicked())
                        Edit(() => bus.Solo = !bus.Solo);
                }
                KeyValue(draw, 28.0f, "Voices", bus.MaxVoices > 0 ? $"{view.Voices} / {bus.MaxVoices}" : view.Voices.ToString());
                KeyValue(draw, 46.0f, "Output", master ? "Device" : bus.Output);
            }
            back.Rect(Rect.FromXYWH(0.5f, 0.5f, StripWidth - 1.0f, StripHeight - 1.0f), selected ? Style.Color(StyleColor.Accent) : new Color32(68, 68, 68, 255), 4.0f);
        }

        private static void KeyValue(Painter draw, float y, string key, string value)
        {
            Color32 dim = Style.Color(StyleColor.TextDim);
            draw.Text(new Vector2(8.0f, y), dim, key);
            float from = 14.0f + Gui.MeasureText(key).x;
            float x = MathF.Max(StripWidth - 8.0f - Gui.MeasureText(value).x, from);
            draw.PushClip(Rect.FromXYWH(from, y, StripWidth - 7.0f - from, 18.0f));
            draw.Text(new Vector2(x, y), dim, value);
            draw.PopClip();
        }

        private void DrawFader(Painter draw, AudioBus bus, byte alpha)
        {
            const float x = 66.0f;
            draw.RectFilled(Rect.FromXYWH(x - 2.0f, FaderTop, 4.0f, FaderHeight), new Color32(20, 20, 20, 255), 2.0f);
            Result hit = Gui.HitArea("##fader", Rect.FromXYWH(x - 13.0f, FaderTop - 8.0f, 26.0f, FaderHeight + 16.0f));
            Gui.Tooltip("Double-click for 0 dB");
            if ((hit & Result.DoubleClicked) != 0)
            {
                _faderHeld = bus.Name;
                Edit(() => bus.Volume = 1.0f);
            }
            else if ((hit & Result.Active) != 0 && _faderHeld != bus.Name && Gui.MouseDown())
            {
                float volume = ToVolume((FaderTop + FaderHeight - Gui.MousePosition.y) / FaderHeight);
                if (volume != bus.Volume)
                    Edit(() => bus.Volume = volume);
                _selected = bus.Name;
            }
            else if (!Gui.MouseDown() && _faderHeld == bus.Name)
                _faderHeld = null;
            float y = YOf(bus.Volume);
            bool lit = hit.Hovered() || (hit & Result.Active) != 0;
            Rect thumb = Rect.FromXYWH(x - 12.0f, MathF.Round(y) - 8.0f, 24.0f, 16.0f);
            draw.RectFilled(thumb, Fade(lit ? new Color32(104, 104, 104, 255) : new Color32(84, 84, 84, 255), alpha), 2.0f);
            draw.RectFilled(Rect.FromXYWH(thumb.min.x, MathF.Round(y) - 1.0f, 24.0f, 2.0f), Fade(new Color32(232, 238, 250, 255), alpha));
        }

        private string? _faderHeld;

        private static void Meter(Painter draw, float x, float level, float hold, byte alpha)
        {
            const float width = 7.0f;
            float bottom = FaderTop + FaderHeight;
            draw.RectFilled(Rect.FromXYWH(x, FaderTop, width, FaderHeight), new Color32(22, 22, 22, 255));
            float height = Math.Clamp(ToPosition(level), 0.0f, 1.0f) * FaderHeight;
            float yellow = ToPosition(0.5f) * FaderHeight;
            float red = ToPosition(1.0f) * FaderHeight;
            void Part(float from, float to, Color32 color)
            {
                float top = MathF.Min(height, to);
                if (top > from)
                    draw.RectFilled(new Rect(new Vector2(x, bottom - top), new Vector2(x + width, bottom - from)), Fade(color, alpha));
            }
            Part(0.0f, yellow, MeterGreen);
            Part(yellow, red, SoloColor);
            Part(red, FaderHeight, MeterRed);
            float peak = Math.Clamp(ToPosition(hold), 0.0f, 1.0f) * FaderHeight;
            if (peak > 1.0f)
                draw.RectFilled(Rect.FromXYWH(x, bottom - peak, width, hold > 1.0f ? 2.0f : 1.0f), hold > 1.0f ? MeterRed : new Color32(196, 196, 196, 255));
        }

        private void DrawDecibels(AudioBus bus, BusView view, float width)
        {
            if (!view.Typing)
                view.Decibels.Text = AudioProjectSettings.ToDecibels(bus.Volume);
            Result result = Gui.TextField("##db", view.Decibels, null, width, TextFieldFlags.None);
            Gui.Tooltip("Volume in dB, up to +6; -inf is silent");
            bool typing = (result & Result.Active) != 0;
            if (view.Typing && !typing && AudioProjectSettings.TryParseDecibels(view.Decibels.Text, out float volume)
                && AudioProjectSettings.ToDecibels(volume) != AudioProjectSettings.ToDecibels(bus.Volume))
                Edit(() => bus.Volume = volume);
            view.Typing = typing;
        }

        private static Color32 Fade(Color32 color, byte alpha) => new(color.r, color.g, color.b, (byte)(color.a * alpha / 255));

        // Fader travel: 40 dB per tenfold, +6 dB at the top.
        private static float ToPosition(float volume) => volume <= 0.0011f ? 0.0f : MathF.Sqrt(volume) / MathF.Pow(10.0f, 0.15f);

        private static float ToVolume(float position)
        {
            float p = Math.Clamp(position, 0.0f, 1.0f);
            return p <= 0.024f ? 0.0f : MathF.Pow(p * MathF.Pow(10.0f, 0.15f), 2.0f);
        }

        private static float YOf(float volume) => FaderTop + FaderHeight * (1.0f - Math.Clamp(ToPosition(volume), 0.0f, 1.0f));

        private BusView ViewOf(string bus)
        {
            if (!_views.TryGetValue(bus, out BusView? view))
                _views[bus] = view = new BusView();
            return view;
        }

        private void ReadMeters()
        {
            long now = Environment.TickCount64;
            float seconds = Math.Clamp((now - _lastMeter) / 1000.0f, 0.0f, 0.25f);
            _lastMeter = now;
            float fall = MathF.Pow(0.02f, seconds);
            float holdFall = MathF.Pow(0.45f, seconds);
            Span<AudioBusStatus> status = stackalloc AudioBusStatus[64];
            int count = Math.Min(Math.Min(AudioMixer.GetStatus(status), status.Length), _driver.Applied.Count);
            for (int i = 0; i < count; i++)
            {
                BusView view = ViewOf(_driver.Applied[i]);
                view.Left = MathF.Max(status[i].PeakLeft, view.Left * fall);
                view.Right = MathF.Max(status[i].PeakRight, view.Right * fall);
                view.Hold = MathF.Max(MathF.Max(view.Left, view.Right), view.Hold * holdFall);
                view.Voices = status[i].Voices;
            }
            _voiceCount = AudioMixer.GetVoices(_voices);
            _heard = ViewOf(AudioMixer.Master).Voices;
            _virtual = 0;
            _shown.Clear();
            foreach (ref readonly AudioVoiceInfo voice in _voices.AsSpan(0, Math.Min(_voiceCount, _voices.Length)))
            {
                bool heard = voice.Status == AudioPlayStatus.Playing;
                if (voice.Status >= AudioPlayStatus.Silent)
                    _virtual++;
                if ((heard || !_playingOnly) && _driver.Draft.IsUnder(BusName(voice), _selected))
                    _shown.Add(voice);
            }
        }

        private string BusName(in AudioVoiceInfo voice) => voice.Bus < _driver.Applied.Count ? _driver.Applied[(int)voice.Bus] : AudioMixer.Master;

        // ------------------------------------------------------------
        // Voices
        // ------------------------------------------------------------
        private void DrawVoices(float bodyHeight)
        {
            using var card = Gui.Card("##am_voices", "Voices", Icon.Wave, null, AssetIndex.AudioColor);
            int limit = _driver.Draft.MaxVoices;
            float width = MathF.Max(Gui.AvailableSize.x, 120.0f);
            string usage = $"{_heard} of {limit} voices, {_virtual} virtual";
            using (var bar = Gui.Canvas("##am_usage", new Vector2(width, 20.0f)))
            {
                float textWidth = MathF.Max(Gui.MeasureText(usage).x, 170.0f);
                float barWidth = MathF.Max(width - textWidth - 12.0f, 40.0f);
                bar.Draw.RectFilled(Rect.FromXYWH(2.0f, 6.0f, barWidth, 8.0f), new Color32(22, 22, 22, 255), 2.0f);
                float used = Math.Clamp(_heard / (float)limit, 0.0f, 1.0f) * barWidth;
                if (used > 0.0f)
                    bar.Draw.RectFilled(Rect.FromXYWH(2.0f, 6.0f, used, 8.0f), _heard >= limit ? SoloColor : Style.Color(StyleColor.Accent), 2.0f);
                bar.Draw.Text(new Vector2(width - Gui.MeasureText(usage).x - 2.0f, MathF.Round(10.0f - Gui.MeasureText("A").y * 0.5f)), Style.Color(StyleColor.Text), usage);
            }
            using (var row = Gui.Canvas("##am_filter", new Vector2(width, ToolRow)))
            {
                string on = _shown.Count > MostListed ? $"First {MostListed} of {_shown.Count} on {_selected}" : $"{_shown.Count} on {_selected}";
                row.Draw.Text(new Vector2(2.0f, MathF.Round(ToolRow * 0.5f - Gui.MeasureText("A").y * 0.5f)), Style.Color(StyleColor.TextDim), on);
                float w = ToggleButton.Measure("Playing Only", null, false);
                if (ToggleButton.Draw(row.Draw, "##only", Rect.FromXYWH(width - w - 1.0f, 0.0f, w, ToolRow), Icon.None, null, "Playing Only", null,
                    "Hide virtual voices", _playingOnly, true, ToggleDot.Check).Clicked())
                    _playingOnly = !_playingOnly;
            }
            float[] columns = { 8.0f, width * 0.34f, width * 0.52f, width * 0.63f, width * 0.76f };
            using (var head = Gui.Canvas("##am_columns", new Vector2(width, RowHeight)))
            {
                head.Draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, RowHeight), Style.Color(StyleColor.PanelHeaderBg));
                Cells(head.Draw, columns, width, Style.Color(StyleColor.TextDim), "Event", "Bus", "Priority", "Level", "State");
            }
            _voiceList.Count = Math.Min(_shown.Count, MostListed);
            _voiceList.RowHeight = RowHeight;
            float height = MathF.Max(bodyHeight - StripHeight - 178.0f, 5 * RowHeight);
            using ListScope list = Gui.List("##am_voice_rows", ref _voiceList, new Vector2(0.0f, height));
            if (!list.IsOpen)
                return;
            for (int i = _voiceList.First; i < _voiceList.Last && i < _shown.Count; ++i)
            {
                AudioVoiceInfo voice = _shown[i];
                using ListRowScope row = Gui.ListRow(i, false);
                bool playing = voice.Status == AudioPlayStatus.Playing;
                Cells(row.Draw, columns, width, Style.Color(playing ? StyleColor.Text : StyleColor.TextDim), EventName(voice.Event), BusName(voice),
                    voice.Priority.ToString(), AudioProjectSettings.ToDecibels(voice.Level) + " dB", StateOf(voice));
            }
        }

        private static void Cells(Painter draw, float[] columns, float width, Color32 color, params ReadOnlySpan<string> texts)
        {
            float y = MathF.Round((RowHeight - Gui.MeasureText("A").y) * 0.5f);
            for (int i = 0; i < texts.Length; i++)
            {
                float right = i + 1 < columns.Length ? columns[i + 1] - 6.0f : width;
                draw.PushClip(new Rect(new Vector2(columns[i], 0.0f), new Vector2(right, RowHeight)));
                draw.Text(new Vector2(columns[i], y), color, texts[i]);
                draw.PopClip();
            }
        }

        private static string EventName(ResourceGUID guid) => AudioEventLibrary.Find(guid.ToString())?.Id ?? "Preview";

        private string StateOf(in AudioVoiceInfo voice)
        {
            switch (voice.Status)
            {
                case AudioPlayStatus.Playing: return "Playing";
                case AudioPlayStatus.Paused: return "Paused";
                case AudioPlayStatus.Silent: return "Virtual: silent";
                case AudioPlayStatus.OverLimit: return "Virtual: over the limit";
            }
            string bus = BusName(voice);
            for (string at = bus; at.Length > 0 && _driver.Draft.Find(at) is { } b; at = b.Output)
                if (b.MaxVoices > 0 && ViewOf(at).Voices >= b.MaxVoices)
                    return $"Virtual: {at} is full";
            return $"Virtual: {bus} is full";
        }

        // ------------------------------------------------------------
        // Properties
        // ------------------------------------------------------------
        private void DrawProperties(AudioBus bus)
        {
            bool master = bus.Name == AudioMixer.Master;
            bool builtIn = AudioProjectSettings.IsBuiltIn(bus.Name);
            using (Gui.Horizontal(EditorStyle.BarGap))
            {
                using (var icon = Gui.Canvas("##side_icon", new Vector2(18.0f, 18.0f)))
                    icon.Draw.Icon(master ? Icon.Audio : Icon.Stack, new Vector2(9.0f, 9.0f), 15.0f, BusColor);
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label(bus.Name);
                Gui.FlexibleSpace();
                Gui.Label(builtIn ? "Built-in bus" : "Bus");
            }
            Gui.Space(2.0f);
            if (_rightTab is 0 or 1)
                DrawBusSettings(bus, master, builtIn);
            if (_rightTab == 0)
                Gui.Space(2.0f);
            if (_rightTab is 0 or 2)
                DrawVoiceLimit();
            if (_rightTab == 0)
                Gui.Space(2.0f);
            if (_rightTab is 0 or 3)
                DrawUsedBy(bus);
        }

        private void DrawBusSettings(AudioBus bus, bool master, bool builtIn)
        {
            using var card = Gui.Card("##am_bus", "Bus Settings", Icon.Audio, null, BusColor);
            if (builtIn)
            {
                Gui.PropertyLabel("Name", bus.Name);
                Gui.Tooltip("Built-in buses keep their names");
            }
            else
            {
                if (_shownName != bus.Name)
                {
                    _shownName = bus.Name;
                    _name.Text = bus.Name;
                }
                Gui.Field("Name", _name);
                Gui.Tooltip("Save moves its events to the new name");
                string typed = _name.Text.Trim();
                string? problem = typed == bus.Name ? null : _driver.Draft.NameProblem(typed, bus.Name);
                if (problem is not null)
                    Gui.Label(problem);
                if (!Gui.ItemActive && typed != bus.Name)
                {
                    if (problem is null && _driver.Draft.Rename(bus.Name, typed) is null)
                    {
                        _selected = typed;
                        _driver.Changed();
                    }
                    _shownName = null;
                }
            }
            if (master)
                Gui.PropertyLabel("Output", "Audio device");
            else
            {
                string[] outputs = _driver.Draft.Tree().Select(t => t.Bus.Name).Where(n => !_driver.Draft.IsUnder(n, bus.Name)).ToArray();
                int output = Array.IndexOf(outputs, bus.Output);
                if (Gui.Combo("Output", ref output, outputs) && output >= 0 && _driver.Draft.SetOutput(bus.Name, outputs[output]) is null)
                    _driver.Changed();
                Gui.Tooltip("The output's volume, mute and limit apply to this bus too");
            }
            Span<float> db = stackalloc float[1] { bus.Volume <= 0.0011f ? -60.0f : MathF.Round(20.0f * MathF.Log10(bus.Volume), 1) };
            if (Gui.Field("Volume", db, NumberFieldStyle.Ranged(-60.0f, 6.0f, "dB")))
            {
                bus.Volume = db[0] <= -59.0f ? 0.0f : MathF.Pow(10.0f, MathF.Min(db[0], 6.0f) / 20.0f);
                _driver.Changed();
            }
            Gui.Tooltip("Up to +6 dB; -60 is silent");
            bool mute = bus.Mute;
            if (Gui.Checkbox("Mute", ref mute))
                Edit(() => bus.Mute = mute);
            int most = bus.MaxVoices;
            if (Gui.Field("Max Voices", ref most))
                Edit(() => bus.MaxVoices = Math.Clamp(most, 0, AudioProjectSettings.MostVoices));
            Gui.Tooltip("Voices this bus may use, with the buses that play into it; 0 = no limit of its own");
            if (bus.MaxVoices > 0)
            {
                int full = (int)bus.WhenFull;
                if (Gui.Combo("When Full", ref full, _whenFull))
                    Edit(() => bus.WhenFull = (AudioBusFull)full);
                Gui.Tooltip("What happens when another sound plays on a full bus");
            }
        }

        private void DrawVoiceLimit()
        {
            using var card = Gui.Card("##am_limit", "Voice Limit", Icon.Clock, null, Style.Color(StyleColor.Icon));
            int voices = _driver.Draft.MaxVoices;
            if (Gui.Field("Max Voices", ref voices))
                Edit(() => _driver.Draft.MaxVoices = Math.Clamp(voices, 1, AudioProjectSettings.MostVoices));
            Gui.Tooltip("For the whole project. When it is reached, the lowest priorities go virtual: they keep their place but make no sound. Priority 0 is the most important, 255 the least.");
        }

        private void DrawUsedBy(AudioBus bus)
        {
            using var card = Gui.Card("##am_used", "Used By", Icon.Note, null, new Color32(169, 139, 224, 255));
            List<AudioEventEntry> users = _driver.UsersOf(bus.Name).ToList();
            float width = MathF.Max(Gui.AvailableSize.x, 60.0f);
            int listed = Math.Min(users.Count, 100);
            for (int i = 0; i < listed; i++)
            {
                AudioEventEntry e = users[i];
                using var row = Gui.Canvas("##user" + i, new Vector2(width, RowHeight));
                if (row.Interaction.Hovered())
                    row.Draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, RowHeight), Style.Color(StyleColor.ButtonHover), 2.0f);
                row.Draw.Icon(e.File is not null ? Icon.Note : Icon.Wave, new Vector2(10.0f, RowHeight * 0.5f), 12.0f, e.File is not null ? new Color32(169, 139, 224, 255) : AssetIndex.AudioColor);
                row.Draw.Text(new Vector2(22.0f, MathF.Round((RowHeight - Gui.MeasureText("A").y) * 0.5f)), Style.Color(StyleColor.Text), e.Id);
                if (row.Interaction.Clicked())
                    _after = () => AudioEventsPanel.Open(e.Guid);
            }
            using (var foot = Gui.Canvas("##am_users", new Vector2(width, 18.0f)))
                foot.Draw.Text(new Vector2(2.0f, 2.0f), Style.Color(StyleColor.TextDim), users.Count == 0 ? "No event plays on this bus." : $"{users.Count} event{(users.Count == 1 ? string.Empty : "s")}");
        }

        // ------------------------------------------------------------
        // Hook: XG_UI_TEST_AUDIO_MIXER=<step>,... (one step every 20 frames from frame 90): select:<bus>, volume:<bus>=<dB>,
        // mute:<bus>, solo:<bus>, create:<bus>[><output>], rename:<bus>=<new>, output:<bus>=<bus>, limit:<bus>=<n>,
        // voices:<n>, bus:<event>=<bus>, play:<event>=<count>, tab:<n>, dialog, remove, save, build, revert. Logs [AudioMixer].
        // ------------------------------------------------------------
        public static void UpdateHook()
        {
            if (Environment.GetEnvironmentVariable("XG_UI_TEST_AUDIO_MIXER") is not { Length: > 0 } hook)
                return;
            _hookFrame++;
            string[] steps = hook.Split(',', StringSplitOptions.RemoveEmptyEntries);
            int step = (_hookFrame - 90) / 20;
            if (_hookFrame == 60)
                Open();
            if (_hookFrame < 90 || (_hookFrame - 90) % 20 != 0 || step >= steps.Length || ImUI.RegisteredPanels.OfType<AudioMixerPanel>().FirstOrDefault() is not { } panel)
                return;
            panel.RunStep(steps[step]);
            AudioMixerDriver d = panel._driver;
            Debug.Log($"[AudioMixer] Hook {steps[step]}: selected {panel._selected}, {d.Draft.Buses.Count} buses ({string.Join(" ", d.Draft.Buses.Select(b => $"{b.Name}>{b.Output}={AudioProjectSettings.ToDecibels(b.Volume)}"))}), unsaved {d.HasPendingChanges}, users {d.UsersOf(panel._selected).Count()}, {panel._heard} heard, {panel._virtual} virtual, {panel._voiceCount} plays");
        }

        private void RunStep(string step)
        {
            int colon = step.IndexOf(':');
            string verb = colon < 0 ? step : step[..colon];
            string arg = colon < 0 ? string.Empty : step[(colon + 1)..];
            string[] pair = arg.Split('=', '>');
            string value = pair.Length > 1 ? pair[1] : string.Empty;
            AudioProjectSettings draft = _driver.Draft;
            AudioBus? bus = draft.Find(pair[0]);
            string? error = null;
            switch (verb)
            {
                case "select":
                    _selected = arg;
                    break;
                case "volume" when bus is not null && AudioProjectSettings.TryParseDecibels(value, out float volume):
                    Edit(() => bus.Volume = volume);
                    break;
                case "mute" when bus is not null:
                    Edit(() => bus.Mute = !bus.Mute);
                    break;
                case "solo" when bus is not null:
                    Edit(() => bus.Solo = !bus.Solo);
                    break;
                case "create":
                    error = draft.Create(pair[0], value.Length > 0 ? value : AudioMixer.Master);
                    _selected = pair[0];
                    _driver.Changed();
                    break;
                case "rename":
                    error = draft.Rename(pair[0], value);
                    _selected = value;
                    _driver.Changed();
                    break;
                case "output":
                    error = draft.SetOutput(pair[0], value);
                    _driver.Changed();
                    break;
                case "limit" when bus is not null && int.TryParse(value, out int most):
                    Edit(() => bus.MaxVoices = most);
                    break;
                case "voices" when int.TryParse(arg, out int voices):
                    Edit(() => draft.MaxVoices = voices);
                    break;
                case "bus" when AudioEventLibrary.FindId(pair[0]) is { } e:
                    if (e.File is null)
                        AudioEventLibrary.SetClipBus(e.Path, value);
                    else
                    {
                        AudioEventsDriver.Shared.Draft(e.Guid)!.Bus = value;
                        AudioEventsDriver.Shared.Save();
                    }
                    break;
                case "play" when int.TryParse(value, out int count):
                    for (int i = 0; i < count; i++)
                        Audio.Play(pair[0], PlayMode.IsActive ? AudioPlayOptions.Default with { Loop = true } : AudioPlayOptions.EditorPreview);
                    break;
                case "tab" when int.TryParse(arg, out int tab):
                    _rightTab = tab;
                    break;
                case "dialog":
                    PromptCreate();
                    break;
                case "remove" when draft.Find(_selected) is { } selected:
                    Remove(selected);
                    break;
                case "save":
                    error = _driver.Save();
                    break;
                case "build":
                    GameSettingsBuilder.Write();
                    break;
                case "revert":
                    _driver.Revert();
                    break;
                default:
                    error = "unknown step";
                    break;
            }
            if (error is not null)
                Debug.LogWarning($"[AudioMixer] Hook {step}: {error}");
        }
    }
}
