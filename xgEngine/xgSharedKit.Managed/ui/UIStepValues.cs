// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;

namespace xg.ui
{
    public enum UINameKind
    {
        Control,
        State,
    }

    // A text that names a control of the document's Control Profile, or a state of its theme: the editor offers them.
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Parameter)]
    public sealed class UINameAttribute : PropertyAttribute
    {
        public UINameAttribute(UINameKind kind) => Kind = kind;
        public UINameKind Kind { get; }
    }

    // The signals most menus need. A graph can use an enum of the project instead; Closing and Back work by their names.
    [Signal]
    public enum MenuSignal
    {
        // The document is asked to close. It stays until the flows this starts are over.
        Closing,
        // Esc, or B on a gamepad.
        Back,
        Confirmed,
        Cancelled,
    }

    // An element of a UI Document, as a value of a Step: its id, or a name when the document isn't known.
    public sealed class UIElementRef : ISerializedValue
    {
        public string Id = string.Empty;

        public UIElementRef()
        {
        }

        public UIElementRef(string id) => Id = id;

        public bool IsNone => Id.Length == 0;

        public JsonNode WriteJSON() => JsonValue.Create(Id)!;
        public void ReadJSON(JsonNode node) => Id = node is JsonValue value && value.TryGetValue(out string? id) ? id : string.Empty;
        public override string ToString() => Id.Length > 0 ? Id : "None";
    }

    // One property an Animate Step moves. Without From it starts at what it shows, without To it ends at the element's own
    // value. Both are written as in a .xui, tokens included.
    public sealed class UIMove
    {
        public UIProperty Property;
        public JsonNode? From;
        public JsonNode? To;
    }

    // What an Animate or Stagger Step moves: {"Opacity": {"from": 0}, "OffsetY": {"from": 40, "to": 0}}.
    public sealed class UIMoves : ISerializedValue
    {
        public List<UIMove> Moves { get; } = new();

        public static UIMoves Of(params (UIProperty Property, JsonNode? From, JsonNode? To)[] moves)
        {
            UIMoves made = new();
            foreach ((UIProperty property, JsonNode? from, JsonNode? to) in moves)
                made.Moves.Add(new UIMove { Property = property, From = from, To = to });
            return made;
        }

        public JsonNode WriteJSON()
        {
            JsonObject json = new();
            foreach (UIMove move in Moves)
            {
                JsonObject saved = new();
                if (move.From is not null)
                    saved["from"] = move.From.DeepClone();
                if (move.To is not null)
                    saved["to"] = move.To.DeepClone();
                json[move.Property.ToString()] = saved;
            }
            return json;
        }

        public void ReadJSON(JsonNode node)
        {
            Moves.Clear();
            foreach ((string name, JsonNode? saved) in node as JsonObject ?? new JsonObject())
                if (Enum.TryParse(name, true, out UIProperty property) && property < UIProperty.Count && !char.IsDigit(name[0]))
                    Moves.Add(new UIMove { Property = property, From = (saved as JsonObject)?["from"]?.DeepClone(), To = (saved as JsonObject)?["to"]?.DeepClone() });
        }

        public override string ToString() => Moves.Count == 0 ? "Nothing" : string.Join(", ", Moves.Select(m => m.Property));
    }

    // Moves one element's properties in the time of whoever calls Show, until something else moves them.
    internal sealed class UIMotion
    {
        private struct Track
        {
            public UIProperty Property;
            public UIValue From;
            public UIValue To;
            // It ends at the element's own value, so its style counts again.
            public bool ToRest;
            public Operation Operation;
        }

        private readonly List<Track> _tracks = new();
        private UIElement _element = null!;

        // The error, or null.
        public string? Start(UIElement element, UIMoves moves)
        {
            _element = element;
            _tracks.Clear();
            foreach (UIMove move in moves.Moves)
            {
                UIPropertyDef property = UICatalog.Get(move.Property);
                if (!property.Has(UIPropertyFlags.Animatable))
                    return $"{property.Label} can't be animated";
                if (!property.IsFor(element.Type))
                    return $"a {element.Type} has no {property.Label}";
                Track track = new() { Property = move.Property, From = element.Get(move.Property), To = element.GetRest(move.Property), ToRest = move.To is null };
                if (move.From is not null && !element.View.Theme.TryRead(property, move.From, out track.From, out string? error)
                    || move.To is not null && !element.View.Theme.TryRead(property, move.To, out track.To, out error))
                    return error;
                _tracks.Add(track);
            }
            for (int i = 0; i < _tracks.Count; i++)
            {
                Track track = _tracks[i];
                track.Operation = element.View.StartAnimation(element, track.Property);
                _tracks[i] = track;
            }
            return null;
        }

        public bool IsOver => !_element.IsValid || _tracks.TrueForAll(t => t.Operation.IsDone);

        // share: how far it is, after the ease.
        public void Show(float share)
        {
            foreach (Track track in _tracks)
                if (!track.Operation.IsDone)
                    _element.Show(track.Property, new UIValue
                    {
                        X = track.From.X + (track.To.X - track.From.X) * share,
                        Y = track.From.Y + (track.To.Y - track.From.Y) * share,
                        Z = track.From.Z + (track.To.Z - track.From.Z) * share,
                        W = track.From.W + (track.To.W - track.From.W) * share,
                    });
        }

        // What it shows now becomes the start, the element's own value the end.
        public void TurnToRest()
        {
            for (int i = 0; i < _tracks.Count; i++)
            {
                Track track = _tracks[i];
                track.From = _element.Get(track.Property);
                track.To = _element.GetRest(track.Property);
                track.ToRest = true;
                _tracks[i] = track;
            }
        }

        // At its end. Values that were given stay until something else sets them.
        public void Finish()
        {
            Show(1.0f);
            Leave(false, OperationStatus.Succeeded);
        }

        public void Cancel() => Leave(true, OperationStatus.Canceled);

        private void Leave(bool reset, OperationStatus status)
        {
            foreach (Track track in _tracks)
            {
                if (track.Operation.IsDone)
                    continue;
                if (reset || track.ToRest)
                    _element.StopAnimation(track.Property);
                _element.View.EndAnimation(_element, track.Property, status);
            }
            _tracks.Clear();
        }
    }
}
