// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace xg.editor
{
    // What a project calls one trait or layer, and how the editor shows it. Empty icon and colour = the default.
    public sealed class NodeLabel
    {
        public string Name = string.Empty;
        // A built-in Icon name or a project image; IconColor "#rrggbb".
        public string Icon = string.Empty;
        public string IconColor = string.Empty;

        public bool IsNamed => Name.Length > 0;
        internal bool IsEmpty => Name.Length == 0 && Icon.Length == 0 && IconColor.Length == 0;

        // Null = the default icon without a tint.
        public EditorIcon? EditorIcon
        {
            get => Icon.Length == 0 && IconColor.Length == 0 ? null : new EditorIcon(Icon, IconColor.Length == 0 ? null : IconColor);
            set
            {
                Icon = value?.Name ?? string.Empty;
                IconColor = value?.Color?.ToLowerInvariant() ?? string.Empty;
            }
        }
    }

    // The names, icons and colours of 32 traits or layers, in one object keyed by number. They are for the editor only: a
    // built game has the numbers.
    public abstract class NodeLabelSettings
    {
        public const int Count = 32;
        public const int MaxNameLength = 63;

        protected NodeLabelSettings(string key, int first)
        {
            Key = key;
            First = first;
        }

        // The file's object that holds them.
        public string Key { get; }
        // The first one a project can name.
        public int First { get; }
        public NodeLabel[] Labels { get; } = Enumerable.Range(0, Count).Select(_ => new NodeLabel()).ToArray();

        public abstract string Unnamed(int index);

        public string Name(int index) => index >= 0 && index < Count && Labels[index].IsNamed ? Labels[index].Name : Unnamed(index);

        // The one with this name, -1 when there is none.
        public int Find(string name) => name.Length == 0 ? -1 : Array.FindIndex(Labels, l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase));

        // Reads the file's object; false when the file has none.
        protected bool Read(JsonObject? root)
        {
            if (root?[Key] is not JsonObject labels)
                return false;
            foreach ((string key, JsonNode? node) in labels)
            {
                if (!int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out int index) || index < First || index >= Count || node is not JsonObject label)
                    continue;
                Labels[index].Name = Clean(Text(label["name"]));
                Labels[index].Icon = Text(label["icon"]);
                string color = Text(label["iconColor"]);
                Labels[index].IconColor = IsColor(color) ? color.ToLowerInvariant() : string.Empty;
            }
            return true;
        }

        // Writes the object into root; keys it doesn't own stay.
        public void WriteTo(JsonObject root)
        {
            JsonObject labels = new();
            for (int i = First; i < Count; i++)
            {
                NodeLabel label = Labels[i];
                if (label.IsEmpty)
                    continue;
                JsonObject entry = new() { ["name"] = label.Name };
                if (label.Icon.Length > 0)
                    entry["icon"] = label.Icon;
                if (label.IconColor.Length > 0)
                    entry["iconColor"] = label.IconColor;
                labels[i.ToString(CultureInfo.InvariantCulture)] = entry;
            }
            root[Key] = labels;
        }

        protected static string Clean(string name)
        {
            name = name.Trim();
            return name.Length <= MaxNameLength ? name : name[..MaxNameLength].TrimEnd();
        }

        protected static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text ?? string.Empty : string.Empty;

        private static bool IsColor(string text) =>
            text.Length == 7 && text[0] == '#' && uint.TryParse(text.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _);

        // Null when there is no such file, or it can't be read (error says why).
        protected static JsonObject? ReadFile(string path, out string? error)
        {
            error = null;
            try
            {
                return File.Exists(path)
                    ? JsonNode.Parse(File.ReadAllText(path), null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
                    : null;
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                error = $"{Path.GetFileName(path)} can't be read: {e.Message}";
                return null;
            }
        }
    }

    // ProjectSettings/Traits.json: the project's own traits, 8 to 31. The first 8 are the engine's.
    public sealed class TraitProjectSettings : NodeLabelSettings
    {
        public const string Id = "Traits";

        public TraitProjectSettings() : base("traits", 8) { }

        // The open project's (NodeLabelRuntime keeps it current).
        public static TraitProjectSettings Active { get; set; } = new();

        public static string PathIn(string projectRoot) => Path.Combine(projectRoot, "ProjectSettings", Id + ".json");

        public override string Unnamed(int index) => $"Trait {index}";

        public static TraitProjectSettings FromJSON(JsonObject? root)
        {
            TraitProjectSettings settings = new();
            settings.Read(root);
            return settings;
        }

        public static TraitProjectSettings Load(string projectRoot, out string? error) => FromJSON(ReadFile(PathIn(projectRoot), out error));
    }

    // ProjectSettings/Layers.json: the 32 layers. Which ones collide is in the physics settings. Projects from before the
    // file existed have the names in Physics.json; they count until Layers.json is written.
    public sealed class LayerProjectSettings : NodeLabelSettings
    {
        public const string Id = "Layers";
        private const string OldNamesKey = "layers";

        public LayerProjectSettings() : base("layers", 0) => Labels[0].Name = "Default";

        // The open project's (NodeLabelRuntime keeps it current).
        public static LayerProjectSettings Active { get; set; } = new();

        public static string PathIn(string projectRoot) => Path.Combine(projectRoot, "ProjectSettings", Id + ".json");

        public override string Unnamed(int index) => index == 0 ? "Default" : $"Layer {index}";

        // The layers a list offers: Default and the named ones.
        public bool IsListed(int index) => index == 0 || Labels[index].IsNamed;

        // physics: Physics.json, for its old names.
        public static LayerProjectSettings FromJSON(JsonObject? root, JsonObject? physics = null)
        {
            LayerProjectSettings settings = new();
            if (settings.Read(root) || physics?[OldNamesKey] is not JsonArray names)
                return settings;
            for (int i = 0; i < Count && i < names.Count; i++)
                if (i > 0 || Text(names[i]).Trim().Length > 0)
                    settings.Labels[i].Name = Clean(Text(names[i]));
            return settings;
        }

        public static JsonObject? ReadPhysics(string projectRoot) => ReadFile(PhysicsProjectSettings.PathIn(projectRoot), out _);

        public static LayerProjectSettings Load(string projectRoot, out string? error)
        {
            JsonObject? root = ReadFile(PathIn(projectRoot), out error);
            return FromJSON(root, error is null ? ReadPhysics(projectRoot) : null);
        }
    }
}
