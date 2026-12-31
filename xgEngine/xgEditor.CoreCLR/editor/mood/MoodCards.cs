// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The parts of a mood an Inspector tab shows.
    internal enum MoodPart
    {
        All,
        Visuals,
        Audio,
    }

    // The UI state of a mood's cards in one Inspector.
    internal sealed class MoodCardsState
    {
        // Folded and unfolded cards the user clicked; the others are open while they have overrides.
        public Dictionary<string, bool> Open { get; } = new(StringComparer.Ordinal);
        public ContextMenuHost Menu { get; } = new("##mood_menu");
    }

    // A right-clicked row (Setting set) or card title of a mood.
    internal sealed record MoodMenuTarget(MoodDraft Mood, string Type, string? Setting, string Label);

    // The cards that edit a mood, the same in every Inspector: the mood asset's, a Mood Zone's and a scene's. The caller
    // draws its own cards first, then Header (the mood's name) and Draw.
    internal static class MoodCards
    {
        public const string MenuSource = "mood.override";
        private const float RowHeight = 22.0f;
        private const long RefreshMilliseconds = 500;

        private static List<(RenderFeatureTypeInfo Type, ulong Instance)> _features = new();
        private static long _read = -1_000_000;

        // The feature types that run in the project's pipelines (also those added by code) and have settings moods may
        // change, with their first instance.
        internal static List<(RenderFeatureTypeInfo Type, ulong Instance)> Features
        {
            get
            {
                long now = Environment.TickCount64;
                if (now - _read < RefreshMilliseconds)
                    return _features;
                _read = now;
                List<RenderFeatureInstanceInfo> instances = RenderFeatures.GetInstances();
                _features = PipelineTypes.All.Where(t => t.Settings.Any(s => s.InMood))
                    .Select(t => (t, instances.FirstOrDefault(i => i.Type == t.Handle)?.Handle ?? 0UL)).Where(t => t.Item2 != 0).ToList();
                return _features;
            }
        }

        // The tabs after the owner's own: one per part, dimmed while the mood leaves that part alone.
        public static SideTab VisualsTab(MoodDraft? draft) => PartTab("Visuals", Icon.Lighting, AssetIndex.MoodColor, draft?.Draft.Visuals == true, true);

        public static SideTab AudioTab(MoodDraft? draft) => PartTab("Audio", Icon.Wave, AssetIndex.AudioColor, draft?.Draft.Audio == true, false);

        private static SideTab PartTab(string name, Icon icon, Color32 color, bool on, bool divider) =>
            new(on ? name : name + " (None)", icon, on ? color : Style.Color(StyleColor.TextDim)) { DividerBefore = divider };

        // All, Visuals and Audio, the whole strip of an Inspector that shows nothing but a mood and its owner.
        public static MoodPart Tabs(string id, MoodDraft? draft, MoodPart part, TabEdge edge)
        {
            int selected = (int)(MoodTest.Tab ?? part);
            MoodTest.Tab = null;
            SideTabs.Draw(id, 0.0f, edge, new[] { SideTab.All("All"), VisualsTab(draft), AudioTab(draft) }, ref selected);
            return (MoodPart)selected;
        }

        // The mood's name with New... and Duplicate... (the new mood is given to assign) and its other users.
        public static void Header(MoodDraft? draft, string owner, Action<string>? assign)
        {
            using var card = Gui.Card("##mood_name", draft is null ? "Mood" : $"Mood: {AssetNames.DisplayName(draft.Path)}", Icon.Lighting, null, AssetIndex.MoodColor);
            if (draft is null)
                Gui.Label("No mood assigned.");
            if (assign is not null)
            {
                float width = MathF.Max(Gui.AvailableSize.x, 120.0f), cell = MathF.Floor(width / 3.0f);
                using var canvas = Gui.Canvas("##mood_actions", new Vector2(width, RowHeight));
                if (Button(canvas.Draw, "##new", 0.0f, cell, "New...", "Makes a mood and assigns it here", true))
                    AssetCreate.MoodFor(FolderOf(draft), "New Mood", null, path => Assign(path, assign));
                if (Button(canvas.Draw, "##duplicate", cell, cell, "Duplicate...", "Copies this mood and assigns the copy here", draft is { Error: null }) && draft is not null)
                    AssetCreate.MoodFor(FolderOf(draft), AssetNames.DisplayName(draft.Path) + " Copy", draft.Draft, path => Assign(path, assign));
                if (Button(canvas.Draw, "##select", cell * 2.0f, cell, "Select", "Shows the mood asset in the Inspector", draft is not null) && draft is not null)
                    xg.editor.Selection.Set(new AssetRef(draft.Path));
            }
            if (draft is null)
                return;
            IReadOnlyList<string> users = AssetUsers.Of(draft.Guid);
            List<string> others = users.Where(u => u != owner).ToList();
            Gui.PropertyLabel("Used by", (others.Count + (owner.Length > 0 ? 1 : 0)).ToString());
            if (others.Count > 0)
                Gui.Label((owner.Length > 0 ? "Changes also show in " : string.Empty) + string.Join(", ", others.Take(4)) + (others.Count > 4 ? $" and {others.Count - 4} more" : string.Empty));
            if (draft.ReadOnly is string reason)
                Gui.Label(reason);
        }

        public static void Draw(MoodDraft draft, MoodCardsState state, MoodPart part)
        {
            if (draft.Error is not null)
            {
                Gui.Space(2.0f);
                Gui.Label($"This mood can't be read: {draft.Error}");
                return;
            }
            using (Gui.Id(draft.Guid))
            {
                using (Gui.Disabled(draft.ReadOnly is not null))
                {
                    if (part != MoodPart.Audio)
                    {
                        Gui.Space(2.0f);
                        DrawMode(draft);
                        if (draft.Draft.Visuals)
                            DrawVisuals(draft, state);
                    }
                    if (part != MoodPart.Visuals)
                    {
                        Gui.Space(2.0f);
                        DrawAudio(draft);
                    }
                }
                DrawPending(draft);
                state.Menu.OnGUI();
            }
        }

        private static void DrawMode(MoodDraft draft)
        {
            MoodAsset asset = draft.Draft;
            using var card = Gui.Card("##mood_visuals", "Visuals", Icon.Lighting, null, asset.Visuals ? AssetIndex.MoodColor : Style.Color(StyleColor.TextDim));
            bool visuals = asset.Visuals;
            if (KitGui.ChoiceRow("mood_visuals", "Visuals", KitGui.LabelWidth(Gui.AvailableSize.x), ref visuals,
                    ("None", "This mood doesn't change the visuals; what is below it shows. Its values stay in the file", true),
                    ("Override", "The values marked * replace what is below", true)))
                asset.Visuals = visuals;
            int count = asset.OverrideCount;
            if (!visuals)
                Gui.Label("Doesn't change the visuals.");
            if (!visuals && count == 0)
                return;
            Gui.Label(!visuals ? $"{count} override(s) kept in the file."
                : count == 0 ? "No overrides yet: edit a value below to override it." : $"{count} override(s)");
        }

        private static void DrawAudio(MoodDraft draft)
        {
            MoodAsset asset = draft.Draft;
            using (Gui.Card("##mood_audio", "Audio", Icon.Wave, null, asset.Audio ? AssetIndex.AudioColor : Style.Color(StyleColor.TextDim)))
            {
                bool audio = asset.Audio;
                if (KitGui.ChoiceRow("mood_audio", "Audio", KitGui.LabelWidth(Gui.AvailableSize.x), ref audio,
                        ("None", "This mood doesn't change the audio; what is below it is heard. Its values stay in the file", true),
                        ("Override", "The reverb replaces what is below", true)))
                    asset.Audio = audio;
                if (!audio)
                    Gui.Label("Doesn't change the audio.");
                KitGui.WrappedLabel($"Now: {HeardNow()}.");
                Gui.Tooltip(PlayMode.IsActive ? "The reverb at the audio listener" : "The reverb the moods give at the Scene view's camera");
            }
            if (!asset.Audio)
                return;
            Gui.Space(2.0f);
            using var card = Gui.Card("##mood_reverb", "Reverb", Icon.Wave, null, AssetIndex.AudioColor);
            Span<float> value = stackalloc float[1] { asset.Wet };
            if (Gui.Field("Wet", value, NumberFieldStyle.Ranged(0.0f, 1.0f), 0.01f))
                asset.Wet = Math.Clamp(value[0], 0.0f, 1.0f);
            Gui.Tooltip("How much echo there is. 0 makes the place dry");
            value[0] = asset.Decay;
            if (Gui.Field("Decay", value, NumberFieldStyle.Tagged("s"), 0.05f))
                asset.Decay = Math.Clamp(value[0], 0.1f, 20.0f);
            Gui.Tooltip("How long the echo takes to die away: about 0.3 in a closet, 2 to 4 in a hall");
            Gui.Label("Both are set together.");
        }

        // The reverb now and the mood it comes from: at the listener in play mode, else at the Scene view's camera.
        internal static string HeardNow()
        {
            if (Audio.MoodReverbAt(MoodMap.Ear) is not { } reverb)
                return "no echo";
            string? path = reverb.Mood.IsZero ? null : ProjectService.Assets?.PathOf(reverb.Mood.ToString());
            string from = reverb.Mood.IsZero ? "a script" : path is null ? "a missing mood" : AssetNames.DisplayName(path);
            return reverb.Wet < 0.005f ? $"dry, from {from}" : FormattableString.Invariant($"Wet {reverb.Wet:0.00}, Decay {reverb.Decay:0.0} s, from {from}");
        }

        private static void DrawVisuals(MoodDraft draft, MoodCardsState state)
        {
            HashSet<string> shown = new(StringComparer.Ordinal);
            foreach (string id in new[] { Moods.EnvironmentSection, Moods.OutputSection })
                if (PipelineTypes.Section(id) is { } section)
                {
                    shown.Add(id);
                    DrawType(draft, state, section, 0, id == Moods.EnvironmentSection ? Icon.Globe : Icon.Lighting, id == Moods.EnvironmentSection ? ("Mood Only", "No pipeline step has these values; without a mood the engine's defaults run") : null);
                }
            foreach ((RenderFeatureTypeInfo type, ulong instance) in Features)
            {
                shown.Add(type.Id);
                DrawType(draft, state, type, instance, null, null);
            }
            foreach (MoodFeature feature in draft.Draft.Features.Where(f => f.Overrides.Count > 0 && f.Type != Moods.ReverbSection && !shown.Contains(f.Type)).ToList())
            {
                if (PipelineTypes.Find(feature.Type) is { } type)
                {
                    if (feature.Overrides.Any(o => Marked(type, o)))
                        DrawType(draft, state, type, 0, null, ("Not in Pipeline", "None of the project's pipelines has this feature, so these overrides change nothing"));
                }
                else
                    DrawUnknown(draft, state, feature);
            }
            DrawUnmarked(draft);
        }

        private static bool Marked(RenderFeatureTypeInfo type, MoodOverride entry) => type.Settings.Any(s => s.Name == entry.Setting && s.InMood);

        private static bool BeginOpen(MoodCardsState state, string type, int count) => state.Open.TryGetValue(type, out bool open) ? open : count > 0;

        private static void DrawType(MoodDraft draft, MoodCardsState state, RenderFeatureTypeInfo type, ulong instance, Icon? icon, (string Text, string Tooltip)? note)
        {
            MoodFeature? feature = draft.Draft.Find(type.Id);
            int count = feature?.Overrides.Count(o => Marked(type, o)) ?? 0;
            ComponentIcon typeIcon = icon is Icon own ? new ComponentIcon(own, null, AssetIndex.MoodColor) : PipelineEditorView.TypeIcon(type);
            bool before = BeginOpen(state, type.Id, count), open = before;
            Gui.Space(2.0f);
            if (note is { } pill)
                Gui.CardBadge(pill.Text, Style.Color(StyleColor.TextDim), pill.Tooltip);
            if (count > 0)
                Gui.CardBadge(count.ToString(), AssetIndex.MoodColor, $"{count} override(s)");
            using var card = Gui.Card("##type_" + type.Id, type.DisplayName, typeIcon.Icon, typeIcon.Texture, typeIcon.Color, ref open);
            if (Gui.TakeCardRightClick())
                OpenMenu(state, new MoodMenuTarget(draft, type.Id, null, type.DisplayName));
            if (open != before)
                state.Open[type.Id] = open;
            if (!card.IsOpen)
                return;
            if (type.Id == ColorGradingFields.TypeId)
                DrawGradingButtons(draft, type, instance);
            Span<float> values = stackalloc float[4];
            foreach (RenderFeatureSettingInfo setting in type.Settings)
            {
                if (!setting.InMood || !ColorGradingFields.DrawGroup(type.Id, setting.Name))
                    continue;
                float[]? overridden = feature?.Find(setting.Name)?.Value;
                float[] value = overridden ?? (instance != 0 ? RenderFeatures.GetSetting(instance, setting.Name) : null) ?? SettingFields.Default(type, setting);
                int size = Math.Clamp((int)(setting.Size / 4), 1, 4);
                for (int i = 0; i < size; i++)
                    values[i] = i < value.Length ? value[i] : 0.0f;
                Span<float> slice = values[..size];
                if (SettingFields.Draw(setting, overridden is not null ? setting.DisplayName + " *" : setting.DisplayName, slice))
                {
                    draft.Draft.Set(type.Id, setting.Name, slice.ToArray());
                    state.Open.TryAdd(type.Id, true);
                }
                if (Gui.TakeRowRightClick())
                    OpenMenu(state, new MoodMenuTarget(draft, type.Id, setting.Name, setting.DisplayName));
                SettingFields.Hint(type.Id, setting, overridden is not null ? $"{setting.DisplayName} is overridden (*); right-click the row to drop the override"
                    : instance != 0 ? $"{setting.DisplayName} shows the pipeline's value; edit it to override it" : $"{setting.DisplayName} shows the default; edit it to override it");
            }
        }

        private static void DrawGradingButtons(MoodDraft draft, RenderFeatureTypeInfo type, ulong instance)
        {
            ColorGradingFields.DrawButtons(
                name => draft.Draft.Find(type.Id)?.Find(name)?.Value ?? (instance != 0 && type.Settings.FirstOrDefault(s => s.Name == name) is { } setting
                    ? RenderFeatures.GetSetting(instance, setting.Name) : null),
                values =>
                {
                    foreach ((string name, float[] value) in values)
                        draft.Draft.Set(type.Id, name, value);
                },
                () =>
                {
                    foreach (RenderFeatureSettingInfo setting in type.Settings)
                        draft.Draft.Remove(type.Id, setting.Name);
                });
        }

        private static void DrawUnknown(MoodDraft draft, MoodCardsState state, MoodFeature feature)
        {
            Gui.Space(2.0f);
            Gui.CardBadge("Not in Pipeline", Style.Color(StyleColor.TextDim), "No feature type with this id is registered; the overrides stay in the file");
            using var card = Gui.Card("##type_" + feature.Type, feature.Type, Icon.Effects, null, Style.Color(StyleColor.TextDim));
            if (Gui.TakeCardRightClick())
                OpenMenu(state, new MoodMenuTarget(draft, feature.Type, null, feature.Type));
            foreach (MoodOverride entry in feature.Overrides)
            {
                Gui.PropertyLabel(entry.Setting + " *", Format(entry.Value));
                if (Gui.TakeRowRightClick())
                    OpenMenu(state, new MoodMenuTarget(draft, feature.Type, entry.Setting, entry.Setting));
            }
        }

        private static void DrawUnmarked(MoodDraft draft)
        {
            List<(string Type, string Name, MoodOverride Entry)> ignored = new();
            foreach (MoodFeature feature in draft.Draft.Features)
                if ((PipelineTypes.Find(feature.Type) ?? PipelineTypes.Section(feature.Type)) is { } type)
                    ignored.AddRange(feature.Overrides.Where(o => !Marked(type, o)).Select(o => (feature.Type, type.DisplayName, o)));
            if (ignored.Count == 0)
                return;
            Gui.Space(2.0f);
            using var card = Gui.Card("##mood_unmarked", "Not Marked for Moods", Icon.Warning, null, Style.Color(StyleColor.IconWarning));
            Gui.Label("These settings belong to the pipeline, so the overrides are ignored.");
            foreach ((string type, string name, MoodOverride entry) in ignored)
            {
                using (Gui.Horizontal(EditorStyle.BarGap))
                {
                    Gui.Label($"{name}: {entry.Setting} = {Format(entry.Value)}");
                    Gui.FlexibleSpace();
                    if (Gui.Button($"Remove##{type}.{entry.Setting}"))
                        draft.Draft.Remove(type, entry.Setting);
                }
            }
        }

        private static void DrawPending(MoodDraft draft)
        {
            if (!draft.HasPendingChanges)
                return;
            Gui.Space(2.0f);
            using var card = Gui.Card("##mood_pending", "Unapplied changes", Icon.Warning, null, Style.Color(StyleColor.IconWarning));
            float width = MathF.Max(Gui.AvailableSize.x, 90.0f), cell = width * 0.5f;
            using var canvas = Gui.Canvas("##mood_pending_actions", new Vector2(width, RowHeight));
            bool revert = Button(canvas.Draw, "##revert", 0.0f, cell, "Revert", "Drops the changes", true);
            bool apply = Button(canvas.Draw, "##apply", cell, cell, "Apply", "Saves the mood; everything using it changes", draft.ReadOnly is null);
            if (revert)
                draft.Revert();
            else if (apply)
                draft.Apply();
        }

        private static bool Button(Painter draw, string id, float x, float width, string text, string tooltip, bool enabled) =>
            ToggleButton.Draw(draw, id, Rect.FromXYWH(x + 1.0f, 0.0f, width - 2.0f, RowHeight), Icon.None, null, text, null, tooltip, false, enabled, ToggleDot.None).Clicked() && enabled;

        private static void OpenMenu(MoodCardsState state, MoodMenuTarget target) => state.Menu.Open(new ContextMenuContext(MenuSource, new object[] { target }, null));

        private static string FolderOf(MoodDraft? draft)
        {
            string folder = draft is not null && draft.Path.LastIndexOf('/') is int slash and > 0 ? draft.Path[..slash] : AssetIndex.RootFolder;
            return ProjectService.Assets?.WriteBlocked(folder) is null && folder.StartsWith(AssetIndex.RootFolder, StringComparison.OrdinalIgnoreCase) ? folder : AssetIndex.RootFolder;
        }

        internal static void Assign(string path, Action<string> assign)
        {
            if (ProjectService.Assets?.GuidOf(path) is string guid)
                assign(guid);
        }

        private static string Format(float[] value) => string.Join(", ", value.Select(v => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)));
    }

    // Drop Override on a mood's row and Drop All Overrides on a card's title.
    public sealed class MoodContextMenu : IContextMenuTool
    {
        public string ContextMenuGroup => "Mood";

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.Usable;

        public ToolUsability OnContextMenu(ContextMenuContext context) =>
            context.Source == MoodCards.MenuSource && context.TryGet<MoodMenuTarget>(out _) ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public ContextMenuTarget? OnContextMenuTarget(ContextMenuContext context) =>
            context.Source == MoodCards.MenuSource && context.Get<MoodMenuTarget>() is { } target
                ? new ContextMenuTarget(Icon.Lighting, target.Label, AssetNames.DisplayName(target.Mood.Path), AssetIndex.MoodColor) : null;

        public void OnContextMenuGUI(ContextMenu menu, ContextMenuContext context)
        {
            if (context.Get<MoodMenuTarget>() is not { } target)
                return;
            MoodAsset asset = target.Mood.Draft;
            MoodFeature? feature = asset.Find(target.Type);
            bool writable = target.Mood.ReadOnly is null;
            if (target.Setting is string setting)
                menu.Item("Drop Override", Icon.Trash, () => target.Mood.Draft.Remove(target.Type, setting), enabled: writable && feature?.Find(setting) is not null,
                    tooltip: "What is below this mood shows again");
            else
                menu.Item("Drop All Overrides", Icon.Trash, () => target.Mood.DropAll(target.Type), enabled: writable && feature is { Overrides.Count: > 0 }, tooltip: "Drops every override of this card");
        }
    }
}
