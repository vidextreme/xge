// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
using System.Globalization;
using System.Text.Json.Nodes;

namespace xg
{
    public enum ControlInteraction : byte
    {
        Default,
        Press,
        Hold,
        Tap,
        DoubleTap,
    }

    public enum ControlScheme : byte
    {
        Any,
        KeyboardMouse,
        Gamepad,
    }

    // One binding of a control: a path (Button, Axis1D, Axis2D) or the part paths of a composite.
    public sealed class ControlBinding
    {
        public ControlBindingType Type;
        public string Path = string.Empty;
        // Composite2D: Up, Down, Left, Right. Composite1D: Negative, Positive.
        public string[] Parts = Array.Empty<string>();
        public string Name = string.Empty;
        public ControlScheme Scheme;
        public ControlInteraction Interaction;
        // Press threshold when an axis is read as a button (0 = the default 0.5).
        public float Threshold;
        public string Processors = string.Empty;

        public bool IsComposite => Type == ControlBindingType.Composite2D || Type == ControlBindingType.Composite1D;

        public static ControlBinding FromPath(string path)
        {
            if (ControlPath.CompositeShortcut(path) is string[] parts)
            {
                string name = path[(path.IndexOf('/') + 1)..];
                return new ControlBinding { Type = ControlBindingType.Composite2D, Parts = parts, Name = name, Scheme = SchemeOf(parts[0]) };
            }
            return new ControlBinding { Type = ControlPath.InferType(path), Path = path, Scheme = SchemeOf(path) };
        }

        public static ControlScheme SchemeOf(string path)
        {
            if (path.StartsWith("Gamepad", StringComparison.OrdinalIgnoreCase))
                return ControlScheme.Gamepad;
            if (path.StartsWith("Keyboard", StringComparison.OrdinalIgnoreCase) || path.StartsWith("Mouse", StringComparison.OrdinalIgnoreCase))
                return ControlScheme.KeyboardMouse;
            return ControlScheme.Any;
        }

        public string DisplayName => IsComposite ? (Name.Length > 0 ? Name : Type == ControlBindingType.Composite2D ? "2D Composite" : "1D Composite") : Path;

        public ControlBinding Clone()
        {
            ControlBinding copy = (ControlBinding)MemberwiseClone();
            copy.Parts = (string[])Parts.Clone();
            return copy;
        }

        public bool SameAs(ControlBinding other) =>
            Type == other.Type && Path == other.Path && Name == other.Name && Scheme == other.Scheme && Interaction == other.Interaction &&
            Threshold == other.Threshold && Processors == other.Processors && Parts.AsSpan().SequenceEqual(other.Parts);

        internal JsonObject ToJSON()
        {
            JsonObject json = new() { ["type"] = Type.ToString() };
            if (IsComposite)
            {
                string[] names = Type == ControlBindingType.Composite2D ? ControlPath.Composite2DParts : ControlPath.Composite1DParts;
                JsonObject parts = new();
                for (int i = 0; i < names.Length; i++)
                    parts[names[i].ToLowerInvariant()] = i < Parts.Length ? Parts[i] : string.Empty;
                json["parts"] = parts;
                if (Name.Length > 0)
                    json["name"] = Name;
            }
            else
                json["path"] = Path;
            if (Scheme != ControlScheme.Any)
                json["scheme"] = Scheme.ToString();
            if (Interaction != ControlInteraction.Default)
                json["interaction"] = Interaction.ToString();
            if (Threshold > 0.0f)
                json["threshold"] = Threshold;
            if (Processors.Length > 0)
                json["processors"] = Processors;
            return json;
        }

        internal static ControlBinding FromJSON(JsonObject json)
        {
            ControlBinding binding = new();
            Enum.TryParse(json["type"]?.GetValue<string>(), true, out binding.Type);
            binding.Path = json["path"]?.GetValue<string>() ?? string.Empty;
            binding.Name = json["name"]?.GetValue<string>() ?? string.Empty;
            if (binding.IsComposite)
            {
                string[] names = binding.Type == ControlBindingType.Composite2D ? ControlPath.Composite2DParts : ControlPath.Composite1DParts;
                binding.Parts = new string[names.Length];
                JsonObject? parts = json["parts"] as JsonObject;
                for (int i = 0; i < names.Length; i++)
                    binding.Parts[i] = parts?[names[i].ToLowerInvariant()]?.GetValue<string>() ?? string.Empty;
            }
            Enum.TryParse(json["scheme"]?.GetValue<string>(), true, out binding.Scheme);
            Enum.TryParse(json["interaction"]?.GetValue<string>(), true, out binding.Interaction);
            if (json["threshold"] is JsonValue threshold && threshold.TryGetValue(out double t))
                binding.Threshold = (float)t;
            binding.Processors = json["processors"]?.GetValue<string>() ?? string.Empty;
            return binding;
        }
    }

    public sealed class ControlEntry
    {
        public List<ControlBinding> Bindings = new();

        public ControlEntry Clone() => new() { Bindings = Bindings.Select(b => b.Clone()).ToList() };
    }

    // The bindings of a Control Profile: control IDs by enum member name, in file order. The runtime form of a .xcc
    // (the editor file adds the embedded meta).
    public sealed class ControlProfileData
    {
        public const int Version = 1;

        public string EnumName = string.Empty;
        public List<KeyValuePair<string, ControlEntry>> Controls = new();

        public ControlEntry? Find(string name)
        {
            foreach (var pair in Controls)
                if (pair.Key == name)
                    return pair.Value;
            return null;
        }

        public ControlEntry GetOrAdd(string name)
        {
            if (Find(name) is ControlEntry entry)
                return entry;
            entry = new ControlEntry();
            Controls.Add(new KeyValuePair<string, ControlEntry>(name, entry));
            return entry;
        }

        public ControlProfileData Clone() => new()
        {
            EnumName = EnumName,
            Controls = Controls.Select(pair => new KeyValuePair<string, ControlEntry>(pair.Key, pair.Value.Clone())).ToList(),
        };

        public JsonObject ToJSON()
        {
            JsonObject controls = new();
            foreach (var pair in Controls)
            {
                JsonArray bindings = new();
                foreach (ControlBinding binding in pair.Value.Bindings)
                    bindings.Add(binding.ToJSON());
                controls[pair.Key] = new JsonObject { ["bindings"] = bindings };
            }
            return new JsonObject { ["version"] = Version, ["enum"] = EnumName, ["controls"] = controls };
        }

        public static ControlProfileData FromJSON(JsonObject json)
        {
            ControlProfileData data = new() { EnumName = json["enum"]?.GetValue<string>() ?? string.Empty };
            if (json["controls"] is JsonObject controls)
            {
                foreach (var pair in controls)
                {
                    ControlEntry entry = new();
                    if (pair.Value?["bindings"] is JsonArray bindings)
                        foreach (JsonNode? binding in bindings)
                            if (binding is JsonObject b)
                                entry.Bindings.Add(ControlBinding.FromJSON(b));
                    data.Controls.Add(new KeyValuePair<string, ControlEntry>(pair.Key, entry));
                }
            }
            return data;
        }

        public static ControlProfileData? Parse(string text)
        {
            try
            {
                return JsonNode.Parse(text) is JsonObject json ? FromJSON(json) : null;
            }
            catch (System.Text.Json.JsonException)
            {
                return null;
            }
        }

        public static string FormatFloat(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    }
}
