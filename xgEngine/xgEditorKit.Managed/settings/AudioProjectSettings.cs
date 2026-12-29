// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;

namespace xg.editor
{
    // The project's audio mixer (ProjectSettings/Audio.json): how many voices are heard at once, how walls are
    // looked for and the buses, the master
    // first. The five built-in buses always exist. The Audio Mixer panel edits it; a player build gets it in
    // GameSettings.xgs (or a config's "AudioSettings" table).
    public sealed class AudioProjectSettings
    {
        public const string Id = "Audio";
        public const string MaxVoicesKey = "maxVoices";
        public const string BusesKey = "buses";
        public const string RaysPerFrameKey = "raysPerFrame";
        public const string IgnoredLayersKey = "ignoredLayers";
        public const int MostVoices = 512;
        public const int MostRays = 1024;
        public const float MaxVolume = 2.0f;

        private static readonly string[] _builtIn = { AudioMixer.Master, "Music", AudioMixer.DefaultBus, "Voice", "UI" };
        private static readonly string[] _whenFull = { "stopOldest", "stopQuietest", "dontPlay" };

        // Where each saved (or new) bus name went since the last save: renamed, or to the output of a removed bus. Saving
        // rewrites the events on them.
        private readonly Dictionary<string, string> _moves = new(StringComparer.Ordinal);

        public int MaxVoices = AudioMixer.DefaultMaxVoices;
        // Rays per frame that look for walls between sounds and the listener.
        public int RaysPerFrame = AudioMixer.DefaultRaysPerFrame;
        // Collision layers whose colliders are walls; the file lists the ones left out.
        public uint OcclusionLayers = ~0u;
        public readonly List<AudioBus> Buses = _builtIn.Select(name => new AudioBus { Name = name, Output = name == AudioMixer.Master ? string.Empty : AudioMixer.Master }).ToList();

        // The open project's saved settings (the editor's AudioMixerDriver keeps it current).
        public static AudioProjectSettings Active { get; set; } = new();

        public static string PathIn(string projectRoot) => System.IO.Path.Combine(projectRoot, "ProjectSettings", Id + ".json");

        public static bool IsBuiltIn(string bus) => Array.IndexOf(_builtIn, bus) >= 0;

        public AudioBus? Find(string bus) => Buses.Find(b => b.Name == bus);

        public IEnumerable<AudioBus> ChildrenOf(string bus) => Buses.Where(b => b.Name != AudioMixer.Master && b.Output == bus);

        // Whether bus is ancestor or plays into it.
        public bool IsUnder(string bus, string ancestor)
        {
            string at = bus;
            for (int i = 0; i <= Buses.Count && at.Length > 0; i++)
            {
                if (at == ancestor)
                    return true;
                at = Find(at)?.Output ?? string.Empty;
            }
            return false;
        }

        // The buses as a tree from the master, each with its depth; closed buses hide what plays into them.
        public List<(AudioBus Bus, int Depth)> Tree(ISet<string>? closed = null)
        {
            List<(AudioBus, int)> rows = new();
            void Add(AudioBus bus, int depth)
            {
                rows.Add((bus, depth));
                if (closed?.Contains(bus.Name) == true)
                    return;
                foreach (AudioBus child in ChildrenOf(bus.Name))
                    Add(child, depth + 1);
            }
            Add(Buses[0], 0);
            return rows;
        }

        // Why a bus can't have this name, or null.
        public string? NameProblem(string name, string? current = null)
        {
            if (string.IsNullOrWhiteSpace(name))
                return "Enter a name";
            if (name.Trim() != name)
                return "A bus name can't start or end with a space";
            if (name.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c)))
                return "A bus name can't contain that character";
            return Buses.Any(b => b.Name != current && string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase)) ? "That bus already exists" : null;
        }

        public string? Create(string name, string output)
        {
            if (NameProblem(name) is { } problem)
                return problem;
            Buses.Add(new AudioBus { Name = name, Output = Find(output) is null ? AudioMixer.Master : output });
            _moves[name] = name;
            return null;
        }

        public string? Rename(string bus, string name)
        {
            if (bus == name)
                return null;
            if (IsBuiltIn(bus) || Find(bus) is not { } found)
                return $"{bus} can't be renamed";
            if (NameProblem(name, bus) is { } problem)
                return problem;
            foreach (AudioBus child in ChildrenOf(bus).ToList())
                child.Output = name;
            found.Name = name;
            Move(bus, name);
            return null;
        }

        // What played into it plays into its output instead.
        public string? Remove(string bus)
        {
            if (IsBuiltIn(bus) || Find(bus) is not { } found)
                return $"{bus} can't be removed";
            foreach (AudioBus child in ChildrenOf(bus).ToList())
                child.Output = found.Output;
            Buses.Remove(found);
            Move(bus, found.Output);
            return null;
        }

        public string? SetOutput(string bus, string output)
        {
            if (bus == AudioMixer.Master || Find(bus) is not { } found || Find(output) is null)
                return $"{bus} can't play into {output}";
            if (IsUnder(output, bus))
                return $"{output} plays into {bus}";
            found.Output = output;
            return null;
        }

        // The bus an event with this bus name plays on now.
        public string Resolve(string bus)
        {
            string name = string.IsNullOrEmpty(bus) ? AudioMixer.DefaultBus : bus;
            if (_moves.TryGetValue(name, out string? moved))
                name = moved;
            return Find(name) is null ? AudioMixer.Master : name;
        }

        // Saved bus names that go by another name now.
        public IEnumerable<(string From, string To)> Moves => _moves.Where(m => m.Key != m.Value).Select(m => (m.Key, m.Value));

        public void ClearMoves() => _moves.Clear();

        // Every bus followed since the last save, new ones included; undo keeps them with the settings.
        public IReadOnlyDictionary<string, string> Followed => _moves;

        public void RestoreMoves(IEnumerable<KeyValuePair<string, string>> moves)
        {
            _moves.Clear();
            foreach ((string from, string to) in moves)
                _moves[from] = to;
        }

        private void Move(string from, string to)
        {
            foreach (string key in _moves.Keys.ToList())
                if (_moves[key] == from)
                    _moves[key] = to;
            _moves.TryAdd(from, to);
        }

        public static AudioProjectSettings FromJSON(JsonObject? root)
        {
            AudioProjectSettings settings = new();
            if (root is null)
                return settings;
            settings.MaxVoices = Math.Clamp((int)Number(root[MaxVoicesKey], settings.MaxVoices), 1, MostVoices);
            settings.RaysPerFrame = Math.Clamp((int)Number(root[RaysPerFrameKey], settings.RaysPerFrame), 1, MostRays);
            if (root[IgnoredLayersKey] is JsonArray ignored)
                foreach (JsonNode? layer in ignored)
                    if (Number(layer, -1.0f) is >= 0.0f and < PhysicsProjectSettings.LayerCount and var index)
                        settings.OcclusionLayers &= ~(1u << (int)index);
            if (root[BusesKey] is not JsonArray buses)
                return settings;
            foreach (JsonNode? node in buses)
            {
                if (node is not JsonObject o || Text(o["name"]) is not { Length: > 0 } name)
                    continue;
                AudioBus? bus = settings.Find(name);
                if (bus is null)
                {
                    if (settings.NameProblem(name) is not null)
                        continue;
                    settings.Buses.Add(bus = new AudioBus { Name = name });
                }
                if (name != AudioMixer.Master)
                    bus.Output = Text(o["output"]) is { Length: > 0 } output ? output : AudioMixer.Master;
                bus.Volume = Math.Clamp(Number(o["volume"], 1.0f), 0.0f, MaxVolume);
                bus.Mute = o["mute"] is JsonValue mute && mute.TryGetValue(out bool on) && on;
                bus.MaxVoices = Math.Clamp((int)Number(o["maxVoices"], 0.0f), 0, MostVoices);
                bus.WhenFull = (AudioBusFull)Math.Max(Array.IndexOf(_whenFull, Text(o["whenFull"])), 0);
            }
            foreach (AudioBus bus in settings.Buses.Skip(1))
                if (settings.Find(bus.Output) is null || !settings.IsUnder(bus.Output, AudioMixer.Master))
                    bus.Output = AudioMixer.Master;
            return settings;
        }

        public void WriteTo(JsonObject root)
        {
            root[MaxVoicesKey] = MaxVoices;
            root[RaysPerFrameKey] = RaysPerFrame;
            root[IgnoredLayersKey] = new JsonArray(Enumerable.Range(0, PhysicsProjectSettings.LayerCount).Where(i => (OcclusionLayers & (1u << i)) == 0).Select(i => (JsonNode?)i).ToArray());
            JsonArray buses = new();
            foreach (AudioBus bus in Buses)
            {
                JsonObject o = new() { ["name"] = bus.Name };
                if (bus.Output.Length > 0)
                    o["output"] = bus.Output;
                o["volume"] = Math.Round((double)bus.Volume, 5);
                o["mute"] = bus.Mute;
                o["maxVoices"] = bus.MaxVoices;
                o["whenFull"] = _whenFull[(int)bus.WhenFull];
                buses.Add((JsonNode)o);
            }
            root[BusesKey] = buses;
        }

        // The "AudioSettings" table of a player.
        public JsonObject ToConfigTable()
        {
            JsonObject table = new();
            WriteTo(table);
            return table;
        }

        // "-1.9", "+3.0", "-inf" for a linear volume.
        public static string ToDecibels(float volume)
        {
            if (volume <= 0.0011f)
                return "-inf";
            double db = 20.0 * Math.Log10(volume);
            if (Math.Abs(db) < 0.05)
                return "0.0";
            return (db > 0.0 ? "+" : string.Empty) + db.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
        }

        // A typed level in dB ("-6", "+3 dB", "-inf") as a linear volume, at most +6 dB.
        public static bool TryParseDecibels(string text, out float volume)
        {
            volume = 0.0f;
            string t = text.Trim();
            if (t.EndsWith("db", StringComparison.OrdinalIgnoreCase))
                t = t[..^2].TrimEnd();
            if (t.StartsWith("-inf", StringComparison.OrdinalIgnoreCase))
                return true;
            if (!double.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double db) || !double.IsFinite(db))
                return false;
            volume = db <= -59.0 ? 0.0f : (float)Math.Pow(10.0, Math.Min(db, 6.0) / 20.0);
            return true;
        }

        private static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text ?? string.Empty : string.Empty;

        private static float Number(JsonNode? node, float fallback)
        {
            if (node is not JsonValue value)
                return fallback;
            if (value.TryGetValue(out double d))
                return double.IsFinite(d) ? (float)d : fallback;
            return value.TryGetValue(out int i) ? i : value.TryGetValue(out float f) && float.IsFinite(f) ? f : fallback;
        }
    }
}
