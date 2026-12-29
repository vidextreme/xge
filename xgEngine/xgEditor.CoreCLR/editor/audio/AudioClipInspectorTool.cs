// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The selected audio clip's settings as a draft: its audio event (Event ID, Use As, playback) in the meta's process
    // settings and its import settings. Apply writes the meta, which rebuilds the clip (event changes skip decoding).
    public sealed class AudioClipDriver : IAssetDriver
    {
        public AudioClipDriver(string path)
        {
            Path = path;
            Tags = new TagDraft(() => Path);
            Load();
            AssetDrafts.Add(this);
        }

        public string Path { get; }
        public AudioEventSettings SavedEvent { get; private set; } = new(string.Empty);
        public AudioEventSettings Event { get; set; } = new(string.Empty);
        public AudioImportSettings SavedImport { get; private set; } = new();
        public AudioImportSettings Import { get; set; } = new();
        public string? Error { get; private set; }
        public TagDraft Tags { get; }
        public AudioWave Wave { get; } = new();

        public bool HasPendingChanges => Error is null && (Event != SavedEvent || Import != SavedImport || Tags.IsDirty);

        public void Apply()
        {
            if (Error is not null || ProjectService.Assets is not { } assets)
                return;
            Tags.Apply();
            if (Event.Problem() is { } problem)
            {
                Debug.LogWarning($"[Audio] {Path} isn't saved: {problem}");
                return;
            }
            try
            {
                AssetMeta meta = AssetMetaStore.Read(assets.FullPath(Path));
                if (Import != SavedImport)
                {
                    var import = meta.ImportSettings;
                    Import.WriteTo(import);
                    if (!assets.SetImportSettings(Path, import))
                        return;
                    Wave.Invalidate();
                }
                if (Event != SavedEvent)
                {
                    var process = meta.ProcessSettings;
                    Event.WriteTo(process);
                    if (!assets.SetProcessSettings(Path, process))
                        return;
                }
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                Debug.LogError($"[Audio] Could not save the settings of {Path}: {e.Message}");
                return;
            }
            SavedEvent = Event;
            SavedImport = Import;
            Debug.Log($"[Audio] Saved {Path} (event '{Event.Id}', {Event.UseAs.ToString().ToLowerInvariant()})");
            AssetDrafts.Saved(Path, this);
        }

        string IUndoDraft.UndoName => AssetNames.DisplayName(Path);

        string? IUndoDraft.CaptureUndo() => Error is null ? UndoState.Write(UndoContent(), Tags) : null;

        void IUndoDraft.RestoreUndo(string state)
        {
            System.Text.Json.Nodes.JsonObject content = UndoState.Read(state, Tags);
            Event = AudioEventSettings.From(content["event"]!.AsObject(), Path);
            Import = AudioImportSettings.From(content["import"]!.AsObject());
        }

        private string UndoContent()
        {
            System.Text.Json.Nodes.JsonObject play = new(), import = new();
            Event.WriteTo(play);
            Import.WriteTo(import);
            return new System.Text.Json.Nodes.JsonObject { ["event"] = play, ["import"] = import }.ToJsonString();
        }

        public void Revert()
        {
            Tags.Revert();
            Event = SavedEvent;
            Import = SavedImport;
        }

        public void Reload() => Load();

        // Takes the event settings written to the meta by someone else (an event gaining or losing this clip): a clean
        // draft follows them, an edited one keeps its edits.
        public void FollowMeta()
        {
            try
            {
                AudioEventSettings saved = AudioEventSettings.From(AssetMetaStore.Read(ProjectService.Assets?.FullPath(Path) ?? Path).ProcessSettings, Path);
                bool follows = Event == SavedEvent && Event != saved;
                if (follows)
                    Event = saved;
                SavedEvent = saved;
                if (follows)
                    UndoDrafts.Settle(this);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                Debug.LogWarning($"[Audio] Could not reread {Path}: {e.Message}");
            }
        }

        public void Dispose()
        {
            Wave.Dispose();
            AssetDrafts.Remove(this);
        }

        private void Load()
        {
            try
            {
                AssetMeta meta = AssetMetaStore.Read(ProjectService.Assets?.FullPath(Path) ?? Path);
                SavedEvent = Event = AudioEventSettings.From(meta.ProcessSettings, Path);
                SavedImport = Import = AudioImportSettings.From(meta.ImportSettings);
                Error = null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                Error = e.Message;
            }
        }
    }

    // A clip's decoded samples for the Inspector: peaks for the waveform (decoded on a worker) and a preview sound.
    public sealed class AudioWave : IDisposable
    {
        public const int Buckets = 512;

        private string? _path;
        private int _generation;
        private bool _loading;
        private AudioSound _sound;
        private AudioPlay _play;
        private double _playStarted;

        public AudioPCM? PCM { get; private set; }
        public float[]? Min { get; private set; }
        public float[]? Max { get; private set; }
        public string? Error { get; private set; }
        public bool IsLoading => _loading;
        public bool IsPlaying => _play.IsValid && Audio.IsPlaying(_play);
        // Seconds into the preview, or -1.
        public double PlayPosition => IsPlaying ? Math.Max(0.0, Environment.TickCount64 / 1000.0 - _playStarted) : -1.0;

        public void Request(string fullPath, AudioImportSettings import)
        {
            if (_path == fullPath && (PCM is not null || _loading || Error is not null))
                return;
            StopPreview();
            _path = fullPath;
            int generation = ++_generation;
            _loading = true;
            Error = null;
            PCM = null;
            int channels = import.ForceMono ? 1 : 0;
            int rate = import.SampleRate;
            Jobs.Schedule(() =>
            {
                AudioPCM? pcm = null;
                string? error = null;
                float[]? min = null, max = null;
                try
                {
                    short[]? samples = Audio.Decode(File.ReadAllBytes(fullPath), channels, rate, out int c, out int r);
                    if (samples is null)
                        error = "The audio can't be decoded";
                    else
                    {
                        pcm = new AudioPCM(samples, c, r);
                        (min, max) = Peaks(pcm);
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    error = e.Message;
                }
                Jobs.Schedule(() =>
                {
                    if (generation != _generation)
                        return;
                    _loading = false;
                    PCM = pcm;
                    Min = min;
                    Max = max;
                    Error = error;
                }, JobQueue.Main);
            });
        }

        public void Invalidate()
        {
            StopPreview();
            _path = null;
            _generation++;
            _loading = false;
            PCM = null;
            Min = Max = null;
        }

        // The waveform as the clip Inspector shows it: per-pixel min/max columns over a midline, and the playhead while it
        // previews (pitch and loop of that preview), or at position seconds when it isn't negative.
        public static readonly Color32 WaveformColor = new(255, 216, 110, 255);

        public void Draw(Painter draw, float width, float height, double pitch, bool loop, double position = -1.0)
        {
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, height), Style.Color(StyleColor.ViewportBg), 3.0f);
            float mid = height * 0.5f;
            draw.Line(new Vector2(0.0f, mid), new Vector2(width, mid), new Color32(255, 255, 255, 30));
            if (Min is not { } min || Max is not { } max)
            {
                draw.Text(new Vector2(8.0f, mid - 7.0f), Style.Color(StyleColor.TextDim), Error ?? (IsLoading ? "Decoding..." : "No samples"));
                return;
            }
            int columns = Math.Max(1, (int)width);
            Color32 color = WaveformColor;
            for (int x = 0; x < columns; x++)
            {
                int b = x * Buckets / columns;
                float top = mid - max[b] * (mid - 2.0f);
                float bottom = mid - min[b] * (mid - 2.0f);
                draw.Line(new Vector2(x + 0.5f, top), new Vector2(x + 0.5f, MathF.Max(bottom, top + 1.0f)), color);
            }
            if (PCM is { } pcm && (position >= 0.0 ? position : PlayPosition) is var at and >= 0.0 && pcm.Seconds > 0.0)
            {
                double t = at * pitch;
                if (loop)
                    t %= pcm.Seconds;
                float px = (float)Math.Min(t / pcm.Seconds, 1.0) * width;
                draw.Line(new Vector2(px, 0.0f), new Vector2(px, height), new Color32(255, 255, 255, 200), 1.5f);
            }
        }

        public void TogglePreview(AudioEventSettings settings)
        {
            if (IsPlaying)
            {
                StopPreview();
                return;
            }
            if (PCM is not { } pcm || !Audio.IsAvailable)
                return;
            if (!_sound.IsValid)
                _sound = Audio.CreateClip("preview", pcm.Samples, pcm.Channels, pcm.SampleRate);
            AudioPlayOptions options = AudioPlayOptions.EditorPreview;
            options.Volume = settings.Volume;
            options.Pitch = settings.Pitch;
            options.Loop = settings.Loop;
            _play = Audio.Play(_sound, options);
            _playStarted = Environment.TickCount64 / 1000.0;
        }

        public void StopPreview()
        {
            if (_play.IsValid)
                Audio.Stop(_play);
            _play = default;
            if (_sound.IsValid)
                Audio.Destroy(_sound);
            _sound = default;
        }

        public void Dispose() => Invalidate();

        private static (float[] min, float[] max) Peaks(AudioPCM pcm)
        {
            float[] min = new float[Buckets];
            float[] max = new float[Buckets];
            long frames = pcm.FrameCount;
            int channels = pcm.Channels;
            for (int b = 0; b < Buckets; b++)
            {
                long from = frames * b / Buckets;
                long to = Math.Max(from + 1, frames * (b + 1) / Buckets);
                float lo = 0.0f, hi = 0.0f;
                long step = Math.Max(1, (to - from) / 256);
                for (long f = from; f < to && f < frames; f += step)
                {
                    float sum = 0.0f;
                    for (int c = 0; c < channels; c++)
                        sum += pcm.Samples[f * channels + c];
                    float v = sum / channels / 32768.0f;
                    lo = MathF.Min(lo, v);
                    hi = MathF.Max(hi, v);
                }
                min[b] = lo;
                max[b] = hi;
            }
            return (min, max);
        }
    }

    public sealed class AudioClipViewState
    {
        private AudioClipDriver? _shown;
        public TagField Tags { get; } = new("##audioclip_tags", TagFieldMode.Asset);
        public TextBuffer EventId { get; } = new(128);

        public void Show(AudioClipDriver? driver)
        {
            if (ReferenceEquals(driver, _shown))
                return;
            _shown = driver;
            Tags.Reset(false);
            EventId.Text = driver?.Event.Id ?? string.Empty;
        }
    }

    // The selected audio clip: its waveform and preview, its own audio event and how it imports.
    [InspectorTool("Audio Clip", Icon = "Audio", Priority = 0, Tooltip = "Waveform, preview, audio event and import settings of the selected audio clip")]
    public sealed class AudioClipInspectorTool : IInspectorTool
    {
        private const float ActionRowHeight = 22.0f;
        private const float WaveHeight = 72.0f;
        private static readonly string[] _useAs = { "Event", "Variation", "Both" };
        private static readonly string[] _loadTypes = { "Decompressed", "Compressed in Memory", "Streamed" };

        public ToolUsability OnSelectItems(object[] selection) =>
            selection.LastOrDefault() is AssetRef asset && AudioClipAssets.IsAudioClip(asset.Path) ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public object? DriverKey(ToolSelection selection) => selection.ActiveObject as AssetRef?;

        public IToolDriver? CreateDriver(ToolSelection selection) =>
            selection.ActiveObject is AssetRef asset ? new AudioClipDriver(asset.Path) : null;

        public void OnInspectorGUI(InspectorToolContext context)
        {
            AudioClipViewState view = context.View.State<AudioClipViewState>();
            AudioClipDriver? driver = context.Driver as AudioClipDriver;
            view.Show(driver);
            using var area = Gui.ScrollArea("##audioclip", default, ScrollAreaFlags.Padded);
            if (!area.IsOpen)
                return;
            Vector2 avail = Gui.AvailableSize;
            Gui.Draw.RectFilled(new Rect(new Vector2(-6.0f, -6.0f), new Vector2(avail.x + 6.0f, 100000.0f)), Style.Color(StyleColor.HeaderBg));

            using (Gui.Horizontal())
            {
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label(driver is not null ? AssetNames.DisplayName(driver.Path) : "Audio Clip");
                Gui.FlexibleSpace();
                context.DrawLock();
            }
            Gui.Space(2.0f);
            if (driver is null || driver.Error is not null || ProjectService.Assets is not { } assets)
            {
                Gui.Label(driver?.Error ?? "This audio clip can't be read.");
                return;
            }

            driver.Wave.Request(assets.FullPath(driver.Path), driver.SavedImport);
            DrawPreview(driver);
            Gui.Space(2.0f);
            DrawEvent(view, driver);
            Gui.Space(2.0f);
            DrawImport(driver, assets);
            if (driver.Event.Problem() is { } problem)
            {
                Gui.Space(2.0f);
                using (Gui.Card("##problem", "Can't Save", Icon.Warning, null, Style.Color(StyleColor.IconWarning)))
                    Gui.Label(problem);
            }
            Gui.Space(2.0f);
            using (Gui.Card("##tags", "Tags", Icon.Tag, null, Style.Color(StyleColor.Icon)))
                view.Tags.OnDraftGUI(assets.Tags, assets.Index, driver.Tags);
            DrawPending(driver);
        }

        private static void DrawPreview(AudioClipDriver driver)
        {
            AudioWave wave = driver.Wave;
            using (Gui.Card("##preview", "Preview", Icon.Audio, null, AssetIndex.AudioColor))
            {
                float width = MathF.Max(Gui.AvailableSize.x, 90.0f);
                using (var canvas = Gui.Canvas("##wave", new Vector2(width, WaveHeight)))
                    wave.Draw(canvas.Draw, width, WaveHeight, driver.Event.Pitch, driver.Event.Loop);
                using (Gui.Horizontal())
                {
                    using (Gui.Disabled(wave.PCM is null || !Audio.IsAvailable))
                    {
                        if (Gui.Button(wave.IsPlaying ? "Stop" : "Play"))
                            wave.TogglePreview(driver.Event);
                    }
                    Gui.Tooltip(Audio.IsAvailable ? "Plays the clip in 2D with the event's volume, pitch and loop" : "No audio backend: set \"AudioModule\": \"xgAudioMiniaudio\" in gameconfig.json");
                    if (wave.PCM is { } info)
                        Gui.Label($"{info.Seconds:0.00} s  ·  {(info.Channels == 1 ? "mono" : info.Channels == 2 ? "stereo" : info.Channels + " ch")}  ·  {info.SampleRate} Hz");
                }
            }
        }

        private static void DrawEvent(AudioClipViewState view, AudioClipDriver driver)
        {
            AudioEventSettings e = driver.Event;
            using (Gui.Card("##event", "Audio Event", Icon.Audio, null, AssetIndex.AudioColor))
            {
                int useAs = (int)e.UseAs;
                if (Gui.Combo("Use As", ref useAs, _useAs))
                {
                    AudioUseAs next = (AudioUseAs)useAs;
                    if (next == AudioUseAs.Event && UsedInOf(driver).Count > 0)
                        ConfirmLeaveEvents(driver);
                    else
                        e = e with { UseAs = next };
                }
                Gui.Tooltip("Event: plays by itself. Variation: only as a member of another event. Both: either way");
                if (view.EventId.Text != e.Id && !Gui.ItemActive)
                    view.EventId.Text = e.Id;
                if (Gui.Field("Event ID", view.EventId))
                    e = e with { Id = view.EventId.Text.Trim() };
                Gui.Tooltip("The name scripts play it by: Audio.Play(\"" + e.Id + "\"). Defaults to the file name");
                if (AudioEventLibrary.IdOf(driver.Path) is { } live && live != e.Id && e.UseAs != AudioUseAs.Variation && e == driver.SavedEvent)
                    Gui.Label($"Plays as '{live}': another clip has this Event ID");
                using (Gui.Disabled(e.UseAs == AudioUseAs.Variation))
                {
                    float volume = e.Volume;
                    if (Gui.Slider("Volume", ref volume, 0.0f, 2.0f))
                        e = e with { Volume = MathF.Max(volume, 0.0f) };
                    float pitch = e.Pitch;
                    if (Gui.Slider("Pitch", ref pitch, 0.25f, 3.0f))
                        e = e with { Pitch = Math.Clamp(pitch, 0.05f, 4.0f) };
                    bool loop = e.Loop;
                    if (Gui.Checkbox("Loop", ref loop))
                        e = e with { Loop = loop };
                    bool spatial = e.Spatial;
                    if (Gui.Checkbox("3D", ref spatial))
                        e = e with { Spatial = spatial };
                    Gui.Tooltip("Positioned at the playing actor, with distance attenuation");
                    using (Gui.Disabled(!e.Spatial))
                    {
                        Span<float> distance = stackalloc float[2] { e.MinDistance, e.MaxDistance };
                        if (Gui.Field("Distance", distance, NumberFieldStyle.Tagged("m")))
                            e = e with { MinDistance = Math.Clamp(distance[0], 0.01f, 10000.0f), MaxDistance = Math.Clamp(distance[1], 0.01f, 100000.0f) };
                        Gui.Tooltip("Full volume up to the first distance, fading out to the second");
                    }
                    string[] buses = AudioMixerDriver.Shared.Choices(e.Bus);
                    int bus = Array.IndexOf(buses, e.Bus);
                    if (Gui.Combo("Bus", ref bus, buses))
                        e = e with { Bus = buses[bus] };
                    Gui.Tooltip("The mixer bus it plays on; edit buses in the Audio Mixer");
                    int maxPlaying = e.MaxPlaying;
                    if (Gui.Field("Max Playing", ref maxPlaying))
                        e = e with { MaxPlaying = Math.Clamp(maxPlaying, 0, 256) };
                    Gui.Tooltip("How many may play at once (the oldest stops); 0 = no limit");
                }
            }
            driver.Event = e;
            if (e.UseAs != AudioUseAs.Event)
            {
                Gui.Space(2.0f);
                DrawUsedIn(view, driver);
            }
        }

        private static List<(AudioEventEntry Event, int Index, float Weight)> UsedInOf(AudioClipDriver driver)
        {
            List<(AudioEventEntry, int, float)> list = new();
            if (ProjectService.Assets?.GuidOf(driver.Path) is not { } guid)
                return list;
            foreach (AudioEventEntry entry in AudioEventLibrary.UsedIn(guid))
            {
                int index = entry.File!.Variations.FindIndex(v => v.Clip == guid);
                if (index >= 0)
                    list.Add((entry, index, entry.File.Variations[index].Weight));
            }
            return list;
        }

        // Switching to Event while the clip is a variation somewhere: asks, then takes it out of those events.
        private static void ConfirmLeaveEvents(AudioClipDriver driver)
        {
            List<(AudioEventEntry Event, int Index, float Weight)> used = UsedInOf(driver);
            ConfirmDialog.Open(new ConfirmRequest
            {
                Title = "Use as Event",
                Message = $"{AssetNames.DisplayName(driver.Path)} is a variation in {used.Count} event(s).",
                Detail = "Using it as an Event only removes it from " + string.Join(", ", used.Select(u => u.Event.Id)) + ".",
                YesLabel = "Remove and Use as Event",
                NoLabel = "Cancel",
                Confirm = () =>
                {
                    AudioEventsDriver events = AudioEventsDriver.Shared;
                    foreach ((AudioEventEntry ev, _, _) in used)
                        if (events.Draft(ev.Guid) is { } draft && ProjectService.Assets?.GuidOf(driver.Path) is { } clip)
                            draft.Variations.RemoveAll(v => v.Clip == clip);
                    foreach (string error in events.Save())
                        Debug.LogWarning($"[AudioEvents] Not saved: {error}");
                    driver.FollowMeta();
                    driver.Event = driver.Event with { UseAs = AudioUseAs.Event, OldUsesPlay = string.Empty };
                    Debug.Log($"[Audio] {driver.Path} left {used.Count} event(s) to be used as an Event");
                },
            });
        }

        private static void DrawUsedIn(AudioClipViewState view, AudioClipDriver driver)
        {
            AudioEventSettings e = driver.Event;
            List<(AudioEventEntry Event, int Index, float Weight)> used = UsedInOf(driver);
            using (Gui.Card("##usedin", "Used In", Icon.Stack, null, AssetIndex.AudioColor))
            {
                if (used.Count == 0)
                    Gui.Label(e.UseAs == AudioUseAs.Variation ? "Not used in any event: nothing plays it." : "Not a variation of any event.");
                foreach ((AudioEventEntry ev, int index, float weight) in used)
                {
                    using (Gui.Horizontal())
                    {
                        if (Gui.Button(ev.Id + "##usedin_" + ev.Guid))
                            AudioEventsPanel.Open(ev.Guid, index);
                        Gui.Tooltip("Open it in the Audio Events editor");
                        Gui.Label($"weight {weight:0.0#}");
                    }
                }
                if (e.UseAs == AudioUseAs.Variation && used.Count > 0)
                {
                    string[] names = used.Select(u => u.Event.Id).Prepend("Nothing").ToArray();
                    int current = used.FindIndex(u => u.Event.Guid == e.OldUsesPlay) + 1;
                    if (Gui.Combo("Old Uses Play", ref current, names))
                        driver.Event = e with { OldUsesPlay = current == 0 ? string.Empty : used[current - 1].Event.Guid };
                    Gui.Tooltip("What already played this clip (picked before it became a variation) plays this event instead");
                }
                List<AudioEventEntry> targets = AudioEventLibrary.Entries
                    .Where(x => x.Kind == AudioEventKind.Variations && used.All(u => u.Event.Guid != x.Guid))
                    .OrderBy(x => x.Id, StringComparer.OrdinalIgnoreCase).ToList();
                using (Gui.Disabled(targets.Count == 0))
                {
                    if (Gui.Button("Add to Event"))
                        Gui.OpenPopup("##add_to_event");
                }
                Gui.Tooltip(targets.Count == 0 ? "There is no other event with variations" : "Add this clip to an event as a variation");
                Rect at = Gui.ItemRect;
                using var popup = Gui.Popup("##add_to_event", new Vector2(at.min.x, at.max.y), new Vector2(240.0f, 0.0f), 4.0f);
                if (popup.IsOpen)
                    foreach (AudioEventEntry target in targets)
                        if (Gui.Button(target.Id + "##addto_" + target.Guid))
                        {
                            AddToEvent(driver, target);
                            Gui.ClosePopup();
                        }
            }
        }

        public static void AddToEvent(AudioClipDriver driver, AudioEventEntry target)
        {
            AudioEventsDriver events = AudioEventsDriver.Shared;
            if (!events.AddVariation(target.Guid, driver.Path))
                return;
            foreach (string error in events.Save())
                Debug.LogWarning($"[AudioEvents] Not saved: {error}");
            driver.FollowMeta();
            Debug.Log($"[Audio] Added {driver.Path} to {target.Id}");
        }

        private static void DrawImport(AudioClipDriver driver, AssetDatabase assets)
        {
            AudioImportSettings import = driver.Import;
            using (Gui.Card("##import", "Import Settings", Icon.Settings, null, Style.Color(StyleColor.Icon)))
            {
                int loadType = (int)import.LoadType;
                if (Gui.Combo("Load Type", ref loadType, _loadTypes))
                    import = import with { LoadType = (AudioLoadType)loadType };
                Gui.Tooltip("Decompressed: decoded once, fastest to play. Streamed: read while playing, for music and long ambience");
                bool mono = import.ForceMono;
                if (Gui.Checkbox("Force Mono", ref mono))
                    import = import with { ForceMono = mono };
                int rate = import.SampleRate;
                if (Gui.Field("Sample Rate", ref rate))
                    import = import with { SampleRate = Math.Clamp(rate, 0, 192000) };
                Gui.Tooltip("Resample to this rate; 0 keeps the file's");
                string full = assets.FullPath(driver.Path);
                if (File.Exists(full))
                    Gui.Label($"Source: {System.IO.Path.GetExtension(full).TrimStart('.').ToUpperInvariant()}, {new FileInfo(full).Length / 1024.0:0.#} KB");
            }
            driver.Import = import;
        }

        private static void DrawPending(AudioClipDriver driver)
        {
            if (!driver.HasPendingChanges)
                return;
            Gui.Space(2.0f);
            using (Gui.Card("##pending", "Unapplied changes", Icon.Warning, null, Style.Color(StyleColor.IconWarning)))
            {
                float width = MathF.Max(Gui.AvailableSize.x, 90.0f);
                float cell = width * 0.5f;
                using var canvas = Gui.Canvas("##pending_actions", new Vector2(width, ActionRowHeight));
                bool revert = ToggleButton.Draw(canvas.Draw, "##revert", Rect.FromXYWH(1.0f, 0.0f, cell - 2.0f, ActionRowHeight), Icon.None, null, "Revert", null, null, false, true, ToggleDot.None).Clicked();
                bool apply = ToggleButton.Draw(canvas.Draw, "##apply", Rect.FromXYWH(cell + 1.0f, 0.0f, cell - 2.0f, ActionRowHeight), Icon.None, null, "Apply", null, null, false, true, ToggleDot.None).Clicked();
                if (revert)
                    driver.Revert();
                else if (apply)
                    driver.Apply();
            }
        }
    }
}
