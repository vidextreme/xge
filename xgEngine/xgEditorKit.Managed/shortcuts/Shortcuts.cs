// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using System.Text.Json.Nodes;
using xg.imui;

namespace xg.editor
{
    public enum ShortcutCommandKind
    {
        Tool,
        Button,
        Toggle,
        Panel,
    }

    // Something a shortcut can run: a tool, a button, a toggle or a panel tool, with the default from its attribute.
    public sealed class ShortcutCommand
    {
        public required string Id { get; init; }
        public required string Label { get; init; }
        public required string Category { get; init; }
        public required string Group { get; init; }
        public required ShortcutCommandKind Kind { get; init; }
        // "Global", a panel tool name ("Scene") or several ("Hierarchy, Scene"): where the shortcut works.
        public required string Context { get; init; }
        public Shortcut? Default { get; init; }
        // Runs even while Shortcuts.Blocked holds the others back (ToolLayoutAttribute.ShortcutInPlay).
        public bool InPlay { get; init; }
        // Runs it; returns why it couldn't run, or null.
        internal Func<string?> Run { get; init; } = () => null;
    }

    // Keyboard shortcuts of the editor (Tools.Shortcuts). Defaults come from the Shortcut property of [EditorTool],
    // [ToolButton], [ToolToggle] and [PanelTool]; the user's changes live in the global Shortcuts.json
    // ({"bindings": {"<command id>": "Ctrl+G" | ""}}, "" = no shortcut), the same in every project. Poll runs once a frame
    // from the editor shell: the focused panel's context wins over Global, and a chord's first key waits for the second.
    public sealed class Shortcuts
    {
        public const string BindingsKey = "bindings";
        private const long ChordTimeoutMs = 1500;
        private const long StatusMs = 3000;

        private readonly Tools _tools;
        private readonly HashSet<string> _reported = new();
        private readonly Queue<(KeyChord Chord, string? Context)> _fed = new();
        private List<ShortcutCommand> _commands = new();
        private Dictionary<string, ShortcutCommand> _byId = new();
        private ShortcutBinding[] _bindings = Array.Empty<ShortcutBinding>();
        private Dictionary<string, string> _texts = new();
        private Dictionary<string, string> _overrides = new(StringComparer.Ordinal);
        private int _builtTools = -1;
        private int _builtVersion = -1;
        private KeyChord _pending;
        private long _pendingSince;
        private string _status = string.Empty;
        private long _statusUntil;

        internal Shortcuts(Tools tools) => _tools = tools;

        public static string FilePath => Path.Combine(SettingsPageContext.GlobalFolder, "Shortcuts.json");

        // Increments whenever the bindings change (overrides or registered commands).
        public int Version { get; private set; }

        // While set (a binding field is recording), Poll runs nothing.
        public bool Recording { get; set; }

        // Called with the focused context; true keeps shortcuts from running (e.g. the Game view while playing).
        public Func<string?, bool>? Blocked { get; set; }

        // A short line for the status bar: a pending chord or why a shortcut didn't run.
        public string Status => Environment.TickCount64 < _statusUntil || !_pending.IsEmpty ? _status : string.Empty;

        public IReadOnlyList<ShortcutCommand> Commands
        {
            get
            {
                Ensure();
                return _commands;
            }
        }

        public IReadOnlyDictionary<string, string> Overrides => _overrides;

        public ShortcutCommand? Find(string id)
        {
            Ensure();
            return _byId.GetValueOrDefault(id);
        }

        public Shortcut? Effective(ShortcutCommand command) => ShortcutRules.Effective(command.Default, _overrides, command.Id);

        // The effective shortcut's text for a command id, or null when it has none.
        public string? TextOf(string id)
        {
            Ensure();
            return _texts.GetValueOrDefault(id);
        }

        public IReadOnlyList<ShortcutBinding> Bindings
        {
            get
            {
                Ensure();
                return _bindings;
            }
        }

        // Bindings with another set of overrides (the settings page's draft).
        public List<ShortcutBinding> BindingsWith(IReadOnlyDictionary<string, string> overrides) =>
            Commands.Select(c => new ShortcutBinding(c.Id, c.Label, c.Context, ShortcutRules.Effective(c.Default, overrides, c.Id))).ToList();

        // Reads the global Shortcuts.json; ScriptEntry.Init calls it before the first frame.
        public void Load() => SetOverrides(ReadBindings(new SettingsFile(FilePath)));

        public void SetOverrides(IReadOnlyDictionary<string, string> overrides)
        {
            _overrides = new Dictionary<string, string>(overrides, StringComparer.Ordinal);
            ++Version;
        }

        public static Dictionary<string, string> ReadBindings(SettingsFile file)
        {
            Dictionary<string, string> bindings = new(StringComparer.Ordinal);
            if (file.Draft[BindingsKey] is JsonObject table)
                foreach (KeyValuePair<string, JsonNode?> pair in table)
                    if (pair.Value is JsonValue value && value.TryGetValue(out string? text))
                        bindings[pair.Key] = text;
            return bindings;
        }

        public static void WriteBindings(SettingsFile file, IReadOnlyDictionary<string, string> bindings)
        {
            if (bindings.Count == 0)
            {
                file.Remove(BindingsKey);
                return;
            }
            JsonObject table = new();
            foreach (KeyValuePair<string, string> pair in bindings.OrderBy(p => p.Key, StringComparer.Ordinal))
                table[pair.Key] = pair.Value;
            file.Draft[BindingsKey] = table;
        }

        // The context of a panel: its panel tool name, or null for other panels (only Global shortcuts work there).
        public static string? ContextOf(Panel? panel) =>
            panel is IPanelTool ? panel.GetType().GetCustomAttribute<PanelToolAttribute>()?.Name : null;

        // Queues a chord as if it was pressed (test hooks); context null = the focused panel's.
        public void Feed(KeyChord chord, string? context = null) => _fed.Enqueue((chord, context));

        // Once a frame inside a GUI callback (the editor shell): reads the keyboard and runs what it matches.
        public void Poll()
        {
            if (!Gui.InContext)
                return;
            InputState input = Gui.InputState;
            string? focused = ContextOf(input.FocusedPanel);
            while (_fed.TryDequeue(out var fed))
                Dispatch(fed.Chord, fed.Context ?? focused);
            if (!_pending.IsEmpty && Environment.TickCount64 - _pendingSince > ChordTimeoutMs)
            {
                _pending = default;
                _status = string.Empty;
            }
            if (Recording || input.WantTextInput || input.PopupOpen || Gui.AnyItemActive)
            {
                _pending = default;
                return;
            }
            if (Blocked?.Invoke(focused) ?? false)
            {
                _pending = default;
                PollInPlay(focused);
                return;
            }
            KeyModifiers modifiers = Gui.KeyModifiers;
            foreach (Key key in KeyNames.All)
            {
                if (!Gui.KeyPressed(key, false))
                    continue;
                Dispatch(new KeyChord(key, modifiers), focused);
                return;
            }
        }

        // While blocked: only single-chord shortcuts of InPlay commands.
        private void PollInPlay(string? context)
        {
            Ensure();
            KeyModifiers modifiers = Gui.KeyModifiers;
            foreach (Key key in KeyNames.All)
            {
                if (!Gui.KeyPressed(key, false))
                    continue;
                Shortcut single = new(new KeyChord(key, modifiers));
                if (ShortcutRules.Lookup(_bindings, single, context) is ShortcutBinding binding && _byId.TryGetValue(binding.Id, out ShortcutCommand? command)
                    && command.InPlay)
                    Run(binding, single);
                return;
            }
        }

        private void Dispatch(KeyChord chord, string? context)
        {
            Ensure();
            if (!_pending.IsEmpty)
            {
                Shortcut chorded = new(_pending, chord);
                _pending = default;
                if (chord == new KeyChord(Key.Escape, KeyModifiers.None))
                {
                    SetStatus(string.Empty);
                    return;
                }
                if (ShortcutRules.Lookup(_bindings, chorded, context) is ShortcutBinding hit)
                    Run(hit, chorded);
                else
                    SetStatus($"{chorded} isn't a shortcut here");
                return;
            }
            if (ShortcutRules.StartsChord(_bindings, chord, context))
            {
                _pending = chord;
                _pendingSince = Environment.TickCount64;
                _status = $"{chord} pressed, waiting for the next key…";
                return;
            }
            Shortcut single = new(chord);
            if (ShortcutRules.Lookup(_bindings, single, context) is ShortcutBinding binding)
                Run(binding, single);
        }

        private void Run(ShortcutBinding binding, Shortcut shortcut)
        {
            if (!_byId.TryGetValue(binding.Id, out ShortcutCommand? command))
                return;
            string? error;
            try
            {
                error = command.Run();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                error = e.Message;
            }
            if (error is null)
            {
                Debug.Log($"[Shortcuts] {shortcut} -> {command.Id}");
                SetStatus(string.Empty);
                return;
            }
            Debug.Log($"[Shortcuts] {shortcut} -> {command.Id} refused: {error}");
            SetStatus($"{command.Label}: {error}");
        }

        private void SetStatus(string text)
        {
            _status = text;
            _statusUntil = text.Length == 0 ? 0 : Environment.TickCount64 + StatusMs;
        }

        private void Ensure()
        {
            if (_builtTools != _tools.Version)
            {
                _builtTools = _tools.Version;
                _commands = _tools.CollectShortcutCommands(Report);
                _byId = new Dictionary<string, ShortcutCommand>(StringComparer.Ordinal);
                foreach (ShortcutCommand command in _commands)
                    _byId.TryAdd(command.Id, command);
                ++Version;
            }
            if (_builtVersion == Version)
                return;
            _builtVersion = Version;
            _bindings = _commands.Select(c => new ShortcutBinding(c.Id, c.Label, c.Context, Effective(c))).ToArray();
            _texts = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (ShortcutBinding binding in _bindings)
                if (binding.Shortcut is Shortcut shortcut)
                    _texts.TryAdd(binding.Id, shortcut.ToString());
        }

        private void Report(string message)
        {
            if (_reported.Add(message))
                Debug.LogWarning(message);
        }
    }
}
