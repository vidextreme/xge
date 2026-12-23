// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Shortcuts: the keyboard shortcuts of every tool, button, toggle and tool window, in every project and without one
    // (~/ExtremeFocusGames/XGE/UserSettings/Shortcuts.json). Click a binding and press the keys (a second chord within
    // 0.9 s makes "Ctrl+K, Ctrl+S"); Escape cancels, Backspace removes the shortcut. Conflicts block Apply.
    [ProjectSettingsPage("Shortcuts", Group = "Editor", Icon = "Settings", Priority = 110, Id = "Shortcuts",
        Tooltip = "Keyboard shortcuts of tools, buttons and tool windows, in every project")]
    internal sealed class ShortcutsSettingsPage : ISettingsPage
    {
        private const float RowHeight = 24.0f;
        private const float FieldWidth = 170.0f;
        private const long SecondChordMs = 900;
        private const string AllContexts = "All";

        private static readonly Color32 ConflictColor = new(208, 86, 86);
        private static readonly Color32 ChangedColor = new(224, 160, 64);
        private static readonly Color32 FieldBg = new(26, 26, 26);
        private static readonly Color32 StripeBg = new(255, 255, 255, 8);

        private static string? _recordingId;
        private static readonly List<KeyChord> _recorded = new();
        private static long _recordedAt;
        private static int _describedFrame;
        private static int _frame;
        private static int _contextFilter;
        private static string? _pageHook = Environment.GetEnvironmentVariable("XG_UI_TEST_SHORTCUT_PAGE");
        private static List<(string Text, Shortcut Shortcut, string? Context)>? _feedHook;
        private static int _feedFrames;

        private sealed class Driver : SettingsFileDriver
        {
            public Driver(string path, string label) : base(path) => Label = label;

            public string Label { get; }

            public Dictionary<string, string> Overrides => Shortcuts.ReadBindings(File);

            public void SetOverrides(Dictionary<string, string> overrides) => Shortcuts.WriteBindings(File, overrides);

            public override void Apply()
            {
                base.Apply();
                Subsystem.Get<Tools>()?.Shortcuts.SetOverrides(Overrides);
                Debug.Log($"[Shortcuts] Applied {Overrides.Count} custom binding(s)");
            }

            public override void Dispose() => StopRecording();
        }

        private sealed record Row(ShortcutCommand Command, Shortcut? Shortcut, bool Changed, string? Conflict);

        // Reads the global Shortcuts.json; ScriptEntry.Init calls it before the first frame.
        internal static void Load()
        {
            Tools? tools = Subsystem.Get<Tools>();
            if (tools is null)
                return;
            tools.Shortcuts.Blocked = context => (PlayMode.IsActive && context == "Game") || ScenePanel.Navigating;
            tools.Shortcuts.Load();
        }

        public ISettingsDriver CreateDriver(SettingsPageContext context)
        {
            string path = context.DefaultPath(SettingsScope.Global);
            return new Driver(path, context.Relative(path));
        }

        public IReadOnlyList<SettingsCard> Describe(ISettingsDriver data)
        {
            Driver driver = (Driver)data;
            _describedFrame = _frame;
            Shortcuts? shortcuts = Subsystem.Get<Tools>()?.Shortcuts;
            if (shortcuts is null)
                return [];
            RunPageHook(driver, shortcuts);

            Dictionary<string, string> overrides = driver.Overrides;
            List<ShortcutBinding> bindings = shortcuts.BindingsWith(overrides);
            List<ShortcutConflict> conflicts = ShortcutRules.Conflicts(bindings);
            Dictionary<string, string> conflictOf = new(StringComparer.Ordinal);
            foreach (ShortcutConflict conflict in conflicts)
            {
                conflictOf.TryAdd(conflict.A.Id, conflict.Message);
                conflictOf.TryAdd(conflict.B.Id, conflict.Message);
            }

            List<string> contexts = new() { AllContexts, ShortcutRules.GlobalContext };
            contexts.AddRange(shortcuts.Commands.SelectMany(c => ShortcutRules.Split(c.Context)).Where(c => c != ShortcutRules.GlobalContext).Distinct().OrderBy(c => c, StringComparer.Ordinal));
            _contextFilter = Math.Clamp(_contextFilter, 0, contexts.Count - 1);
            string filter = contexts[_contextFilter];

            List<SettingsCard> cards = new();
            SettingsCard options = new SettingsCard("Shortcuts", SettingsScope.Global, driver.Label)
            {
                Icon = Icon.Settings,
                Description = "Click a shortcut and press the keys. A second key within a moment makes a chord. Escape cancels, Backspace removes it.",
            };
            options.Add(new Setting("context", "Context", () =>
            {
                Gui.Combo("Context", ref _contextFilter, contexts);
                Gui.Tooltip("Show the shortcuts that work everywhere (Global) or in one panel");
            }) { Keywords = "context panel filter scope" });
            options.Add(new Setting("reset", "Reset All to Defaults", () =>
            {
                using (Gui.Disabled(overrides.Count == 0))
                {
                    if (Gui.Button("Reset All to Defaults"))
                    {
                        StopRecording();
                        driver.SetOverrides(new Dictionary<string, string>());
                    }
                }
                Gui.Tooltip("Drop every custom shortcut; Apply saves it");
            }) { Keywords = "reset default restore clear" });
            if (conflicts.Count > 0)
                options.Add(new Setting("conflicts", "Conflicts", () => { }) { Validate = () => conflicts[0].Message });
            cards.Add(options);

            foreach (var group in shortcuts.Commands
                .Where(c => filter == AllContexts || ShortcutRules.Contains(c.Context, filter))
                .GroupBy(c => (c.Category, c.Group)))
            {
                List<Row> rows = group.Select(c =>
                {
                    Shortcut? shortcut = ShortcutRules.Effective(c.Default, overrides, c.Id);
                    return new Row(c, shortcut, overrides.ContainsKey(c.Id) && shortcut != c.Default, conflictOf.GetValueOrDefault(c.Id));
                }).ToList();
                SettingsCard card = new SettingsCard($"{group.Key.Category} > {group.Key.Group}", SettingsScope.Global)
                {
                    Icon = Icon.Cards,
                    DrawBody = () => DrawRows(driver, rows),
                };
                foreach (Row row in rows)
                {
                    card.Add(new Setting(row.Command.Id, row.Command.Label, () => { })
                    {
                        SearchOnly = true,
                        Keywords = $"{row.Shortcut} {row.Command.Context} {row.Command.Kind} shortcut key",
                        Tooltip = row.Shortcut is Shortcut s ? $"Shortcut: {s}" : "No shortcut",
                    });
                }
                cards.Add(card);
            }
            return cards;
        }


        private static void DrawRows(Driver driver, List<Row> rows)
        {
            if (_recordingId is not null)
                Record(driver);
            Color32 text = Style.Color(StyleColor.Text);
            Color32 dim = Style.Color(StyleColor.TextDim);
            for (int i = 0; i < rows.Count; i++)
            {
                Row row = rows[i];
                ShortcutCommand command = row.Command;
                using var id = Gui.Id(command.Id);
                using var canvas = Gui.Canvas("##row", new Vector2(0.0f, RowHeight));
                Painter draw = canvas.Draw;
                Vector2 size = canvas.Size;
                if (i % 2 == 1)
                    draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, size.x, size.y), StripeBg);
                float textY = MathF.Round((RowHeight - Gui.MeasureText("A").y) * 0.5f);

                float fieldX = MathF.Max(size.x - FieldWidth - 30.0f, size.x * 0.55f);
                float contextX = MathF.Max(fieldX - 126.0f, size.x * 0.35f);
                draw.PushClip(Rect.FromXYWH(0.0f, 0.0f, contextX - 6.0f, size.y));
                draw.Text(new Vector2(6.0f, textY), text, command.Label);
                draw.PopClip();
                if (row.Changed)
                    draw.CircleFilled(new Vector2(MathF.Min(10.0f + Gui.MeasureText(command.Label).x, contextX - 10.0f), RowHeight * 0.5f), 3.0f, ChangedColor);
                draw.PushClip(Rect.FromXYWH(contextX, 0.0f, fieldX - contextX - 6.0f, size.y));
                draw.Text(new Vector2(contextX, textY), dim, command.Context);
                draw.PopClip();

                Rect field = Rect.FromXYWH(fieldX, 1.0f, MathF.Min(FieldWidth, size.x - fieldX - 30.0f), RowHeight - 2.0f);
                bool recording = _recordingId == command.Id;
                Result hit = Gui.HitArea("##binding", field);
                Gui.Tooltip(recording ? "Press the keys: Escape cancels, Backspace removes the shortcut" : "Click to change the shortcut");
                draw.RectFilled(field, FieldBg, 2.0f);
                Color32 outline = recording ? Style.Color(StyleColor.Accent) : row.Conflict is not null ? ConflictColor
                    : hit.Hovered() ? Style.Color(StyleColor.ButtonHover) : Style.Color(StyleColor.Outline);
                draw.Rect(field, outline, 2.0f, recording || row.Conflict is not null ? 1.5f : 1.0f);
                string shown = recording
                    ? (_recorded.Count == 0 ? "Press keys…" : $"{string.Join(", ", _recorded)}, …")
                    : row.Shortcut?.ToString() ?? "None";
                Color32 shownColor = recording ? Style.Color(StyleColor.AccentHover) : row.Shortcut is null ? dim : text;
                draw.PushClip(field);
                draw.Text(new Vector2(field.min.x + 6.0f, textY), shownColor, shown);
                draw.PopClip();
                if (hit.Clicked())
                    StartRecording(command.Id);

                Rect reset = Rect.FromXYWH(field.max.x + 6.0f, 3.0f, RowHeight - 6.0f, RowHeight - 6.0f);
                bool resettable = row.Changed || (driver.Overrides.ContainsKey(command.Id) && row.Shortcut != command.Default);
                Result resetHit = Gui.HitArea("##reset", reset);
                if (resettable)
                {
                    Gui.Tooltip(command.Default is Shortcut d ? $"Reset to {d}" : "Reset to no shortcut");
                    if (resetHit.Hovered())
                        draw.RectFilled(reset, Style.Color(StyleColor.ButtonHover), 2.0f);
                    if (resetHit.Clicked())
                    {
                        Dictionary<string, string> overrides = driver.Overrides;
                        overrides.Remove(command.Id);
                        driver.SetOverrides(overrides);
                    }
                }
                draw.Icon(Icon.Rotate, reset.Center, 12.0f, resettable ? text : new Color32(dim.r, dim.g, dim.b, 70));
            }
        }

        private static void StartRecording(string id)
        {
            _recordingId = id;
            _recorded.Clear();
            Tools? tools = Subsystem.Get<Tools>();
            if (tools is not null)
                tools.Shortcuts.Recording = true;
        }

        private static void StopRecording()
        {
            _recordingId = null;
            _recorded.Clear();
            Tools? tools = Subsystem.Get<Tools>();
            if (tools is not null)
                tools.Shortcuts.Recording = false;
        }

        private static void Record(Driver driver)
        {
            string id = _recordingId!;
            KeyModifiers modifiers = Gui.KeyModifiers;
            foreach (Key key in KeyNames.All)
            {
                if (!Gui.KeyPressed(key, false))
                    continue;
                KeyChord chord = new(key, modifiers);
                if (_recorded.Count == 0 && chord == new KeyChord(Key.Escape, KeyModifiers.None))
                {
                    StopRecording();
                    return;
                }
                if (_recorded.Count == 0 && chord == new KeyChord(Key.Backspace, KeyModifiers.None))
                {
                    Commit(driver, id, null);
                    return;
                }
                _recorded.Add(chord);
                _recordedAt = Environment.TickCount64;
                if (_recorded.Count == 2)
                {
                    Commit(driver, id, new Shortcut(_recorded[0], _recorded[1]));
                    return;
                }
                break;
            }
            if (_recorded.Count == 1 && Environment.TickCount64 - _recordedAt > SecondChordMs)
                Commit(driver, id, new Shortcut(_recorded[0]));
        }

        private static void Commit(Driver driver, string id, Shortcut? shortcut)
        {
            StopRecording();
            ShortcutCommand? command = Subsystem.Get<Tools>()?.Shortcuts.Find(id);
            Dictionary<string, string> overrides = driver.Overrides;
            if (command is not null && shortcut == command.Default)
                overrides.Remove(id);
            else
                overrides[id] = shortcut?.ToString() ?? string.Empty;
            driver.SetOverrides(overrides);
            Debug.Log($"[Shortcuts] {id} set to {(shortcut?.ToString() ?? "none")} (not applied yet)");
        }

        // Every frame from the editor shell: stops a recording left behind by a closed dialog and runs
        // XG_UI_TEST_SHORTCUT=<keys>[@<context>][;...] (each entry fed as if pressed, from frame 60, one every 10 frames),
        // after XG_UI_TEST_SHORTCUT_BIND=<command id>=<keys>[;...] (bindings for this run only, never saved).
        internal static void TickTestHook()
        {
            ++_frame;
            if (_recordingId is not null && _frame - _describedFrame > 2)
                StopRecording();
            string? hook = Environment.GetEnvironmentVariable("XG_UI_TEST_SHORTCUT");
            if (hook is null || Subsystem.Get<Tools>() is not Tools tools)
                return;
            if (_feedHook is null)
            {
                _feedHook = new();
                if (Environment.GetEnvironmentVariable("XG_UI_TEST_SHORTCUT_BIND") is string bind)
                {
                    Dictionary<string, string> overrides = new(tools.Shortcuts.Overrides, StringComparer.Ordinal);
                    foreach (string pair in bind.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        int eq = pair.IndexOf('=');
                        if (eq > 0)
                            overrides[pair[..eq]] = pair[(eq + 1)..];
                    }
                    tools.Shortcuts.SetOverrides(overrides);
                    Debug.Log($"[Shortcuts] Test bindings (not saved): {bind}");
                }
                foreach (string entry in hook.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    int at = entry.LastIndexOf('@');
                    string keys = at > 0 ? entry[..at] : entry;
                    string? context = at > 0 ? entry[(at + 1)..] : null;
                    if (Shortcut.TryParse(keys, out Shortcut shortcut))
                        _feedHook.Add((entry, shortcut, context));
                    else
                        Debug.LogWarning($"[Shortcuts] XG_UI_TEST_SHORTCUT: '{keys}' isn't a shortcut");
                }
            }
            ++_feedFrames;
            int index = (_feedFrames - 60) / 10;
            if (_feedFrames < 60 || (_feedFrames - 60) % 10 != 0 || index >= _feedHook.Count)
                return;
            var (text, fed, ctx) = _feedHook[index];
            Debug.Log($"[Shortcuts] Test feed {text}");
            tools.Shortcuts.Feed(fed.First, ctx);
            if (fed.IsChord)
                tools.Shortcuts.Feed(fed.Second, ctx);
        }

        // XG_UI_TEST_SHORTCUT_PAGE=record=<command id>|conflict: with XG_UI_TEST_SETTINGS=Shortcuts, starts recording that
        // binding, or binds the Move tool to Q (the Select tool's key) in the draft.
        private static void RunPageHook(Driver driver, Shortcuts shortcuts)
        {
            if (_pageHook is null)
                return;
            string hook = _pageHook;
            _pageHook = null;
            if (hook.StartsWith("record=", StringComparison.Ordinal))
            {
                StartRecording(hook["record=".Length..]);
                Debug.Log($"[Shortcuts] Page hook recording {_recordingId}");
            }
            else if (hook == "conflict")
            {
                ShortcutCommand? move = shortcuts.Commands.FirstOrDefault(c => c.Label == "Move" && c.Kind == ShortcutCommandKind.Tool);
                ShortcutCommand? select = shortcuts.Commands.FirstOrDefault(c => c.Label == "Select" && c.Kind == ShortcutCommandKind.Tool);
                if (move is null || select is null)
                    return;
                Dictionary<string, string> overrides = driver.Overrides;
                overrides[move.Id] = shortcuts.Effective(select)?.ToString() ?? "Q";
                driver.SetOverrides(overrides);
                List<ShortcutConflict> conflicts = ShortcutRules.Conflicts(shortcuts.BindingsWith(overrides));
                Debug.Log($"[Shortcuts] Page hook conflict: {conflicts.Count} conflict(s){(conflicts.Count > 0 ? ": " + conflicts[0].Message : string.Empty)}");
            }
        }
    }
}
