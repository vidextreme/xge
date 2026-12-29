// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The selected physics material (.xpm) as a draft: Apply writes the file and rebuilds it, so every collider using it
    // picks up the new values.
    public sealed class PhysicsMaterialDriver : IAssetDriver
    {
        public PhysicsMaterialDriver(string path)
        {
            Path = path;
            Tags = new TagDraft(() => Path);
            Load();
            AssetDrafts.Add(this);
        }

        public string Path { get; }
        public PhysicsMaterialAsset Saved { get; private set; } = new();
        public PhysicsMaterialAsset Draft { get; set; } = new();
        public string? Error { get; private set; }

        public bool HasPendingChanges => Error is null && (!Draft.SameAs(Saved) || Tags.IsDirty);

        // Unsaved edits to the asset's user tags.
        public TagDraft Tags { get; }

        public void Apply()
        {
            if (Error is not null || ProjectService.Assets is not { } assets)
                return;
            Tags.Apply();
            if (Draft.SameAs(Saved))
                return;
            if (Draft.Problem() is { } problem)
            {
                Debug.LogWarning($"[Physics] {Path} isn't saved: {problem}");
                return;
            }
            string full = assets.FullPath(Path);
            PhysicsMaterialAsset written = Draft.Clone();
            try
            {
                if (File.Exists(full))
                    written.Meta = PhysicsMaterialAsset.Read(full).Meta ?? written.Meta;
                written.Write(full);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                Debug.LogError($"[Physics] Could not save {Path}: {e.Message}");
                return;
            }
            Saved = written.Clone();
            Draft = written.Clone();
            assets.RequestBuild(Path);
            Debug.Log($"[Physics] Saved {Path} (friction {written.Friction:0.###}, restitution {written.Restitution:0.###}, density {written.Density:0.#})");
            AssetDrafts.Saved(Path, this);
        }

        string IUndoDraft.UndoName => AssetNames.DisplayName(Path);

        string? IUndoDraft.CaptureUndo() => Error is null ? UndoState.Write(Draft.ContentJSON(), Tags) : null;

        void IUndoDraft.RestoreUndo(string state)
        {
            JsonObject? meta = Draft.Meta;
            Draft = PhysicsMaterialAsset.Parse(UndoState.Read(state, Tags).ToJsonString());
            Draft.Meta = meta;
        }

        public void Revert()
        {
            Tags.Revert();
            Draft = Saved.Clone();
        }

        public void Reload() => Load();

        public void Dispose()
        {
            _listening.Stop(0.03f);
            AssetDrafts.Remove(this);
        }

        public bool IsListening => _listening.IsPlaying;

        // Plays the event (None = a built-in loop) as if this material stood in the way, until called again.
        public void Listen(AudioEvent heard)
        {
            if (IsListening)
            {
                _listening.Stop(0.03f);
                return;
            }
            AudioPlayOptions options = AudioPlayOptions.EditorPreview;
            options.Loop = heard.IsNone;
            _listening = heard.IsNone ? Audio.Play(AcousticTestSound.Get(), options) : Audio.Play(heard, options);
            UpdateListening();
        }

        // The sound follows the draft.
        public void UpdateListening()
        {
            float[] through = Draft.Transmission;
            if (IsListening)
                Audio.SetTransmission(_listening, through[0], through[1], through[2]);
        }

        private AudioPlay _listening;

        private void Load()
        {
            try
            {
                Saved = PhysicsMaterialAsset.Read(ProjectService.Assets?.FullPath(Path) ?? Path);
                Draft = Saved.Clone();
                Error = null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                Error = e.Message;
            }
        }
    }

    // Two seconds of chord and hiss: enough lows and highs to hear what a wall takes away.
    internal static class AcousticTestSound
    {
        private const int Rate = 48000;
        private static readonly float[] _notes = { 110.0f, 220.0f, 330.0f, 440.0f, 880.0f };
        private static AudioSound _sound;

        public static AudioSound Get()
        {
            if (_sound.IsValid)
                return _sound;
            float[] samples = new float[Rate * 2];
            Random random = new(7);
            for (int i = 0; i < samples.Length; i++)
            {
                float t = i / (float)Rate;
                float beat = t % 0.5f;
                float pluck = MathF.Exp(-beat * 5.0f) * MathF.Min(beat * 200.0f, 1.0f);
                float hiss = MathF.Exp(-beat * 18.0f) * MathF.Min(beat * 200.0f, 1.0f) * (random.NextSingle() * 2.0f - 1.0f);
                float chord = 0.0f;
                foreach (float note in _notes)
                    chord += MathF.Sin(t * note * MathF.Tau);
                samples[i] = chord * 0.1f * pluck + hiss * 0.3f;
            }
            return _sound = Audio.CreateClip("Listen Through", samples, 1, Rate);
        }
    }

    public sealed class PhysicsMaterialViewState
    {
        // What Listen Through plays; "" = the built-in loop.
        public string Heard = string.Empty;
        public AudioEventPicker HeardPicker { get; } = new();
        // Test hook XG_UI_TEST_LISTEN_THROUGH=1: presses the button 60 draws after the card shows.
        public int ListenHook = Environment.GetEnvironmentVariable("XG_UI_TEST_LISTEN_THROUGH") == "1" ? 60 : 0;

        private PhysicsMaterialDriver? _shown;

        public TagField Tags { get; } = new("##physicsmaterial_tags", TagFieldMode.Asset);

        public void Show(PhysicsMaterialDriver? driver)
        {
            if (ReferenceEquals(driver, _shown))
                return;
            _shown = driver;
            Tags.Reset(false);
        }
    }

    // The surface of the selected physics material: friction, restitution, density, how they combine and how much sound
    // gets through.
    [InspectorTool("Physics Material", Icon = "Physics", Priority = 0, Tooltip = "Friction, bounce, density and acoustics of the selected physics material")]
    public sealed class PhysicsMaterialInspectorTool : IInspectorTool
    {
        private const float ActionRowHeight = 22.0f;
        private static readonly string[] _modes = { "Average", "Minimum", "Multiply", "Maximum" };
        private static readonly string[] _bands = { "Transmission Low", "Transmission Mid", "Transmission High" };
        private static readonly string[] _presets = AcousticPreset.All.Select(p => p.Name).ToArray();
        private static readonly string[] _presetsAndCustom = _presets.Append("Custom").ToArray();

        public ToolUsability OnSelectItems(object[] selection) =>
            selection.LastOrDefault() is AssetRef asset && PhysicsMaterialAsset.IsPhysicsMaterial(asset.Path) ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public object? DriverKey(ToolSelection selection) => selection.ActiveObject as AssetRef?;

        public IToolDriver? CreateDriver(ToolSelection selection) =>
            selection.ActiveObject is AssetRef asset ? new PhysicsMaterialDriver(asset.Path) : null;

        public void OnInspectorGUI(InspectorToolContext context)
        {
            PhysicsMaterialViewState view = context.View.State<PhysicsMaterialViewState>();
            PhysicsMaterialDriver? driver = context.Driver as PhysicsMaterialDriver;
            view.Show(driver);
            using var area = Gui.ScrollArea("##physicsmaterial", default, ScrollAreaFlags.Padded);
            if (!area.IsOpen)
                return;
            Vector2 avail = Gui.AvailableSize;
            Gui.Draw.RectFilled(new Rect(new Vector2(-6.0f, -6.0f), new Vector2(avail.x + 6.0f, 100000.0f)), Style.Color(StyleColor.HeaderBg));

            using (Gui.Horizontal())
            {
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label(driver is not null ? AssetNames.DisplayName(driver.Path) : "Physics Material");
                Gui.FlexibleSpace();
                context.DrawLock();
            }
            Gui.Space(2.0f);
            if (driver is null || driver.Error is not null)
            {
                Gui.Label(driver?.Error ?? "This physics material can't be read.");
                return;
            }

            PhysicsMaterialAsset draft = driver.Draft;
            using (Gui.Card("##surface", "Surface", Icon.Physics, null, AssetIndex.PhysicsMaterialColor))
            {
                float friction = draft.Friction;
                if (Gui.Slider("Friction", ref friction, 0.0f, 1.0f))
                    draft.Friction = MathF.Max(friction, 0.0f);
                Gui.Tooltip("How much it resists sliding: 0 = ice, 1 = rubber");
                float restitution = draft.Restitution;
                if (Gui.Slider("Restitution", ref restitution, 0.0f, 1.0f))
                    draft.Restitution = Math.Clamp(restitution, 0.0f, 1.0f);
                Gui.Tooltip("How much it bounces: 0 = no bounce, 1 = keeps all its speed");
                Span<float> density = stackalloc float[1] { draft.Density };
                if (Gui.Field("Density", density, NumberFieldStyle.Tagged("kg/m³")))
                    draft.Density = MathF.Max(density[0], 0.0f);
                Gui.Tooltip("kg per cubic metre (water 1000); gives the mass of bodies whose Rigid Body mass is 0");
            }
            Gui.Space(2.0f);
            using (Gui.Card("##combine", "Combine", Icon.Stack, null, Style.Color(StyleColor.Icon)))
            {
                int frictionMode = (int)draft.FrictionCombine;
                if (Gui.Combo("Friction Mode", ref frictionMode, _modes))
                    draft.FrictionCombine = (PhysicsCombineMode)frictionMode;
                Gui.Tooltip("How this friction combines with the other collider's; when the two differ, the later mode in the list wins");
                int restitutionMode = (int)draft.RestitutionCombine;
                if (Gui.Combo("Bounce Mode", ref restitutionMode, _modes))
                    draft.RestitutionCombine = (PhysicsCombineMode)restitutionMode;
                Gui.Tooltip("How this restitution combines with the other collider's; when the two differ, the later mode in the list wins");
            }
            Gui.Space(2.0f);
            using (Gui.Card("##acoustics", "Acoustics", Icon.Audio, null, AssetIndex.AudioColor))
                DrawAcoustics(driver, view);
            if (draft.Problem() is { } problem)
            {
                Gui.Space(2.0f);
                using (Gui.Card("##problem", "Can't Save", Icon.Warning, null, Style.Color(StyleColor.IconWarning)))
                    Gui.Label(problem);
            }
            Gui.Space(2.0f);
            using (Gui.Card("##tags", "Tags", Icon.Tag, null, Style.Color(StyleColor.Icon)))
            {
                if (ProjectService.Assets is { } assets)
                    view.Tags.OnDraftGUI(assets.Tags, assets.Index, driver.Tags);
            }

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

        private static void DrawAcoustics(PhysicsMaterialDriver driver, PhysicsMaterialViewState view)
        {
            PhysicsMaterialAsset draft = driver.Draft;
            string current = draft.Preset;
            string[] presets = current.Length > 0 ? _presets : _presetsAndCustom;
            int preset = current.Length > 0 ? Array.IndexOf(_presets, current) : presets.Length - 1;
            if (Gui.Combo("Preset", ref preset, presets) && preset < _presets.Length)
                draft.Preset = _presets[preset];
            Gui.Tooltip("Fills the three values below");
            Span<float> value = stackalloc float[1];
            for (int band = 0; band < 3; band++)
            {
                value[0] = draft.Transmission[band] * 100.0f;
                if (Gui.Field(_bands[band], value, NumberFieldStyle.Ranged(0.0f, 100.0f, "%"), 0.1f))
                    draft.Transmission[band] = Math.Clamp(MathF.Round(value[0] * 100.0f) / 10000.0f, 0.0f, 1.0f);
                Gui.Tooltip("0 = none gets through, 100 = all of it");
            }
            Gui.Label("Share of sound energy that gets through.");
            view.HeardPicker.Field("heard", "Listen With", ref view.Heard);
            using (Gui.Disabled(!Audio.IsAvailable))
                if (Gui.Button(driver.IsListening ? "Stop" : "Listen Through") | (view.ListenHook > 0 && --view.ListenHook == 0))
                    driver.Listen(ResourceID.TryParse(view.Heard, out ResourceID heard) ? new AudioEvent(heard.File) : default);
            Gui.Tooltip(Audio.IsAvailable ? "Plays a sound as if this material stood in the way (None = a built-in loop)" : "The editor has no audio backend");
            driver.UpdateListening();
        }
    }
}
