// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The Audio panel (Bottom slot): what plays now, the buses' levels, and what it costs.
    [PanelTool("Audio", Icon = "Audio", Unique = true, Priority = 9, Tooltip = "What plays now, the buses' levels and the audio load")]
    public sealed class AudioPanel : Panel, IPanelTool
    {
        private const float RowHeight = 20.0f;
        private const int MostListed = 256;
        private static readonly Color32 _busColor = new(85, 133, 208, 255);
        private static readonly Color32 _green = new(95, 154, 88, 255);
        private static readonly Color32 _yellow = new(214, 170, 60, 255);
        private static readonly Color32 _red = new(222, 92, 80, 255);

        private readonly AudioVoiceInfo[] _voices = new AudioVoiceInfo[MostListed];
        private ListState _list;
        private ListState _busList;

        public override string Title => "Audio";
        public override string? MenuPath => "General/Audio";
        public override DockSlot Slot => DockSlot.Bottom;
        public override Icon PanelIcon => Icon.Audio;
        public override PanelFlags Flags => PanelFlags.NoPadding | PanelFlags.NoScrollbar;

        public int InstanceIndex { get; set; }

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.Usable;

        public static void Show()
        {
            bool wasOpen = ImUI.RegisteredPanels.OfType<AudioPanel>().Any(p => p.IsOpen);
            AudioPanel panel = Open<AudioPanel>();
            if (!wasOpen)
                panel.Dock();
            panel.Focus();
        }

        protected override void OnGUI()
        {
            Vector2 size = Gui.AvailableSize;
            if (size.x <= 1.0f || size.y <= 1.0f)
                return;
            AudioMeters.Update();
            int total = AudioMixer.GetVoices(_voices);
            float height = MathF.Max(size.y, 60.0f);
            bool wide = size.x >= 720.0f;
            float side = wide ? Math.Clamp(size.x * 0.26f, 210.0f, 320.0f) : size.x;
            using var all = Gui.ScrollArea("##audio", default, wide ? ScrollAreaFlags.NoScrollbars : ScrollAreaFlags.None);
            if (!all.IsOpen)
                return;
            if (!wide)
            {
                Section("##audio_live", new Vector2(size.x, 190.0f), () => DrawLive(total, 190.0f));
                Section("##audio_buses", new Vector2(size.x, 170.0f), () => DrawBuses(170.0f));
                Section("##audio_load", new Vector2(size.x, 190.0f), DrawLoad);
                return;
            }
            using (Gui.Horizontal(0.0f))
            {
                Section("##audio_live", new Vector2(size.x - side * 2.0f, height), () => DrawLive(total, height));
                Section("##audio_buses", new Vector2(side, height), () => DrawBuses(height));
                Section("##audio_load", new Vector2(side, height), DrawLoad);
            }
        }

        private static void Section(string id, Vector2 size, Action draw)
        {
            using var area = Gui.ScrollArea(id, size, ScrollAreaFlags.Padded);
            if (!area.IsOpen)
                return;
            Vector2 avail = Gui.AvailableSize;
            Gui.Draw.RectFilled(new Rect(new Vector2(-6.0f, -6.0f), new Vector2(avail.x + 6.0f, 100000.0f)), Style.Color(StyleColor.ToolbarBg));
            draw();
        }

        private void DrawLive(int total, float height)
        {
            using var card = Gui.Card("##live", "Live", Icon.Wave, null, AssetIndex.AudioColor);
            float width = MathF.Max(Gui.AvailableSize.x, 120.0f);
            float[] columns = { 8.0f, width * 0.32f, width * 0.6f, width * 0.76f, width * 0.88f };
            using (var head = Gui.Canvas("##columns", new Vector2(width, RowHeight)))
            {
                head.Draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, RowHeight), Style.Color(StyleColor.PanelHeaderBg));
                Cells(head.Draw, columns, width, Style.Color(StyleColor.TextDim), "Event", "Clip", "Bus", "Level", "Reverb");
            }
            int count = Math.Min(total, MostListed);
            if (count == 0)
            {
                Gui.Label("Nothing plays now.");
                return;
            }
            IReadOnlyList<string> buses = AudioMixerDriver.Shared.Applied;
            _list.Count = count;
            _list.RowHeight = RowHeight;
            using ListScope list = Gui.List("##voices", ref _list, new Vector2(0.0f, MathF.Max(height - 76.0f, RowHeight * 2.0f)));
            if (!list.IsOpen)
                return;
            for (int i = _list.First; i < _list.Last && i < count; ++i)
            {
                AudioVoiceInfo voice = _voices[i];
                using ListRowScope row = Gui.ListRow(i, false);
                bool playing = voice.Status == AudioPlayStatus.Playing;
                Cells(row.Draw, columns, width, Style.Color(playing ? StyleColor.Text : StyleColor.TextDim), AudioMixerPanel.EventName(voice.Event), ClipName(voice),
                    voice.Bus < buses.Count ? buses[(int)voice.Bus] : AudioMixer.Master, playing ? AudioProjectSettings.ToDecibels(voice.Level) + " dB" : "Silent",
                    voice.ReverbSend > 0.0f ? $"{voice.ReverbSend * 100.0f:0}%" : "-");
            }
        }

        private static string ClipName(in AudioVoiceInfo voice)
        {
            AudioEventEntry? entry = AudioEventLibrary.Find(voice.Event.ToString());
            if (entry is null)
                return "-";
            if (entry.File is null)
                return AssetNames.DisplayName(entry.Path);
            if (!Audio.TryGetPlayInfo(new AudioPlay(voice.Play), out AudioPlayInfo info) || info.Variation < 0 || info.Variation >= entry.File.Variations.Count)
                return "-";
            return ProjectService.Assets?.PathOf(entry.File.Variations[info.Variation].Clip) is { } path ? AssetNames.DisplayName(path) : "-";
        }

        private void DrawBuses(float height)
        {
            using var card = Gui.Card("##buses", "Buses", Icon.Audio, null, _busColor);
            float width = MathF.Max(Gui.AvailableSize.x, 100.0f);
            IReadOnlyList<string> buses = AudioMixerDriver.Shared.Applied;
            if ((Audio.Capabilities & AudioCaps.OwnsMixer) != 0)
            {
                Gui.Label("The audio middleware owns the mixer.");
                return;
            }
            _busList.Count = buses.Count;
            _busList.RowHeight = RowHeight;
            using ListScope list = Gui.List("##bus_rows", ref _busList, new Vector2(0.0f, MathF.Max(height - 56.0f, RowHeight * 2.0f)));
            if (!list.IsOpen)
                return;
            float left = MathF.Round(width * 0.36f);
            for (int i = _busList.First; i < _busList.Last && i < buses.Count; ++i)
            {
                using ListRowScope row = Gui.ListRow(i, false);
                AudioMeters.Meter meter = AudioMeters.Of(buses[i]);
                Cells(row.Draw, new[] { 4.0f }, left - 4.0f, Style.Color(StyleColor.Text), buses[i]);
                Bar(row.Draw, left, 5.0f, width - left - 14.0f, meter.Left, meter.Hold);
                Bar(row.Draw, left, 11.0f, width - left - 14.0f, meter.Right, meter.Hold);
            }
        }

        // -60 dB to +6 dB.
        private static float PositionOf(float level) => level <= 0.001f ? 0.0f : Math.Clamp((20.0f * MathF.Log10(level) + 60.0f) / 66.0f, 0.0f, 1.0f);

        private static void Bar(Painter draw, float x, float y, float width, float level, float hold)
        {
            draw.RectFilled(Rect.FromXYWH(x, y, width, 4.0f), new Color32(22, 22, 22, 255));
            float end = PositionOf(level), yellow = PositionOf(0.5f), red = PositionOf(1.0f);
            void Part(float from, float to, Color32 color)
            {
                if (MathF.Min(end, to) > from)
                    draw.RectFilled(Rect.FromXYWH(x + from * width, y, (MathF.Min(end, to) - from) * width, 4.0f), color);
            }
            Part(0.0f, yellow, _green);
            Part(yellow, red, _yellow);
            Part(red, 1.0f, _red);
            float peak = PositionOf(hold);
            if (peak > 0.0f)
                draw.RectFilled(Rect.FromXYWH(x + peak * width - 1.0f, y, 1.0f, 4.0f), hold > 1.0f ? _red : new Color32(196, 196, 196, 255));
        }

        private static void DrawLoad()
        {
            using var card = Gui.Card("##load", "Load", Icon.Stats, null, Style.Color(StyleColor.Icon));
            AudioStats stats = Audio.Stats;
            Gui.PropertyLabel("Voices", $"{AudioMeters.Of(AudioMixer.Master).Voices} of {AudioMixerDriver.Shared.Draft.MaxVoices}");
            Gui.Tooltip("Plays that are heard, and the project's voice limit");
            Gui.PropertyLabel("Rays This Frame", $"{stats.Rays} of {stats.RaysPerFrame}");
            Gui.Tooltip("Rays that look for walls and portals; the limit is in Project Settings > Audio");
            Gui.PropertyLabel("Audio Thread", FormattableString.Invariant($"{stats.BackendLoad * 100.0f:0.0}%"));
            Gui.Tooltip("The share of its time the audio thread spends mixing; near 100% the sound breaks up");
            Gui.PropertyLabel("Reverb", stats.ReverbWet >= 0.005f ? FormattableString.Invariant($"{stats.ReverbWet * 100.0f:0}%, {stats.ReverbDecay:0.0} s") : "None");
            Gui.Tooltip("The Reverb Zones at the listener, blended: Wet and Decay");
            Gui.PropertyLabel("Backend", Audio.IsAvailable ? Audio.BackendName : "None");
        }

        internal static void Cells(Painter draw, float[] columns, float width, Color32 color, params ReadOnlySpan<string> texts)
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
    }

    // The card under an Audio Listener: every 3D play as it arrives there.
    public sealed class AudioListenerPreview : IComponentPreview
    {
        private const float RowHeight = 20.0f;
        private const int MostListed = 12;
        private readonly AudioVoiceInfo[] _voices = new AudioVoiceInfo[64];

        public string ComponentType => typeof(AudioListener).FullName!;
        public string Title => "At the Listener";
        public Icon Icon => Icon.Audio;

        public void OnGUI(ActorID actor, object component)
        {
            int count = Math.Min(AudioMixer.GetVoices(_voices), _voices.Length);
            float width = MathF.Max(Gui.AvailableSize.x, 160.0f);
            float[] columns = { 4.0f, width * 0.26f, width * 0.48f, width * 0.62f, width * 0.74f, width * 0.88f };
            int listed = 0;
            for (int i = 0; i < count && listed < MostListed; i++)
            {
                AudioVoiceInfo voice = _voices[i];
                if (voice.Distance < 0.0f)
                    continue;
                if (listed++ == 0)
                    using (var head = Gui.Canvas("##columns", new Vector2(width, RowHeight)))
                    {
                        head.Draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, RowHeight), Style.Color(StyleColor.PanelHeaderBg));
                        AudioPanel.Cells(head.Draw, columns, width, Style.Color(StyleColor.TextDim), "Event", "Path", "Distance", "Gain", "Low-Pass", "Reverb");
                    }
                using var row = Gui.Canvas("##voice" + i, new Vector2(width, RowHeight));
                AudioPanel.Cells(row.Draw, columns, width, Style.Color(voice.Status == AudioPlayStatus.Playing ? StyleColor.Text : StyleColor.TextDim), AudioMixerPanel.EventName(voice.Event),
                    PathOf(voice), FormattableString.Invariant($"{voice.Distance:0.0} m"), FormattableString.Invariant($"{voice.DirectGain:0.00}"),
                    voice.LowPassHz > 0.0f ? FormattableString.Invariant($"{voice.LowPassHz / 1000.0f:0.0} kHz") : "Off", $"{voice.ReverbSend * 100.0f:0}%");
                string heard = voice.Status == AudioPlayStatus.Playing ? $"Heard at {AudioProjectSettings.ToDecibels(voice.Level)} dB" : "Not heard: " + voice.Status;
                Gui.Tooltip(heard);
            }
            if (listed == 0)
                Gui.Label("Play to see 3D sounds here.");
        }

        public void Release()
        {
        }

        private static string PathOf(in AudioVoiceInfo voice)
        {
            if (voice.PortalShare > 0.5f)
                return "Portal";
            if (!Audio.TryGetAcoustics(new AudioPlay(voice.Play), out AudioAcoustics acoustics) || voice.DirectGain > 0.99f)
                return "Clear";
            if (voice.DirectGain < 0.01f)
                return "Blocked";
            return acoustics.Walls switch { 0 => "Partly hidden", 1 => "Through a wall", uint walls => $"Through {walls} walls" };
        }
    }
}
