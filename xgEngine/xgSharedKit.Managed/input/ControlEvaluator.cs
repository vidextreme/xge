// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
using System.Globalization;
using xg.math;

namespace xg
{
    // What a control reads this frame: the axis (buttons give X = 0 or 1), whether it counts as pressed, and which
    // binding won.
    public struct ControlValue
    {
        public Vector2 Axis;
        public bool Pressed;
        public int Binding;

        public readonly float Magnitude => MathF.Max(MathF.Abs(Axis.x), MathF.Abs(Axis.y)) > 0.0f ? Axis.Length() : 0.0f;
    }

    // A binding prepared for evaluation: parsed paths, processors and per-binding interaction state.
    public sealed class ControlBindingRuntime
    {
        public const float DefaultThreshold = 0.5f;
        public const float HoldTime = 0.4f;
        public const float TapTime = 0.25f;
        public const float DoubleTapGap = 0.3f;

        private readonly ControlPath _path;
        private readonly ControlPath[] _parts;
        private readonly List<(string Name, float Value)> _processors = new();
        private bool _rawDown;
        private float _downTime;
        private float _lastTapTime = -1.0f;

        public ControlBindingRuntime(ControlBinding binding)
        {
            Binding = binding;
            ControlPath.TryParse(binding.Path, out _path);
            _parts = new ControlPath[binding.Parts.Length];
            for (int i = 0; i < _parts.Length; i++)
                ControlPath.TryParse(binding.Parts[i], out _parts[i]);
            ParseProcessors(binding.Processors, _processors);
        }

        public ControlBinding Binding { get; }
        public float Threshold => Binding.Threshold > 0.0f ? Binding.Threshold : DefaultThreshold;

        public bool IsValid
        {
            get
            {
                if (!Binding.IsComposite)
                    return _path.IsValid;
                foreach (ControlPath part in _parts)
                    if (part.IsValid)
                        return true;
                return false;
            }
        }

        public static void ParseProcessors(string text, List<(string Name, float Value)> output)
        {
            output.Clear();
            foreach (string raw in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int open = raw.IndexOf('(');
                string name = open < 0 ? raw : raw[..open].Trim();
                float value = 0.0f;
                if (open >= 0)
                {
                    int close = raw.IndexOf(')', open);
                    string arg = raw[(open + 1)..(close < 0 ? raw.Length : close)];
                    float.TryParse(arg, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
                }
                output.Add((name.ToLowerInvariant(), value));
            }
        }

        // Processor names the editor accepts.
        public static readonly string[] ProcessorNames = { "Deadzone", "Scale", "Invert", "InvertX", "InvertY", "Normalize", "Clamp" };

        public static string? ValidateProcessors(string text)
        {
            List<(string Name, float Value)> parsed = new();
            ParseProcessors(text, parsed);
            foreach (var (name, _) in parsed)
                if (!ProcessorNames.Any(known => known.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    return $"Unknown processor \"{name}\" (use {string.Join(", ", ProcessorNames)})";
            return null;
        }

        private Vector2 ReadRaw(in InputStateData state)
        {
            switch (Binding.Type)
            {
                case ControlBindingType.Composite2D:
                {
                    float up = Part(state, 0), down = Part(state, 1), left = Part(state, 2), right = Part(state, 3);
                    Vector2 v = new(right - left, up - down);
                    float length = v.Length();
                    return length > 1.0f ? v * (1.0f / length) : v;
                }
                case ControlBindingType.Composite1D:
                    return new Vector2(Part(state, 1) - Part(state, 0), 0.0f);
                case ControlBindingType.Axis1D:
                    return new Vector2(_path.Read(state).x, 0.0f);
                default:
                    return _path.Read(state);
            }
        }

        private float Part(in InputStateData state, int index) =>
            index < _parts.Length && _parts[index].IsValid ? MathF.Abs(_parts[index].Read(state).x) : 0.0f;

        private Vector2 Process(Vector2 v)
        {
            foreach (var (name, value) in _processors)
            {
                switch (name)
                {
                    case "deadzone":
                    {
                        float zone = Math.Clamp(value, 0.0f, 0.99f);
                        float length = v.Length();
                        v = length <= zone ? default : v * ((length - zone) / (1.0f - zone) / length);
                        break;
                    }
                    case "scale": v *= value == 0.0f ? 1.0f : value; break;
                    case "invert": v = new Vector2(-v.x, -v.y); break;
                    case "invertx": v.x = -v.x; break;
                    case "inverty": v.y = -v.y; break;
                    case "normalize":
                    {
                        float length = v.Length();
                        if (length > 1e-6f)
                            v *= 1.0f / length;
                        break;
                    }
                    case "clamp": v = Vector2.ClampMagnitude(v, value <= 0.0f ? 1.0f : value); break;
                }
            }
            return v;
        }

        // Reads the binding and runs its interaction; time is in seconds since the system started.
        public ControlValue Evaluate(in InputStateData state, float time)
        {
            Vector2 axis = Process(ReadRaw(state));
            float magnitude = axis.Length();
            bool down = magnitude >= Threshold;
            bool wasDown = _rawDown;
            _rawDown = down;
            if (down && !wasDown)
                _downTime = time;
            bool pressed = down;
            switch (Binding.Interaction)
            {
                case ControlInteraction.Hold:
                    pressed = down && time - _downTime >= HoldTime;
                    break;
                case ControlInteraction.Tap:
                    pressed = !down && wasDown && time - _downTime <= TapTime;
                    break;
                case ControlInteraction.DoubleTap:
                    pressed = false;
                    if (!down && wasDown && time - _downTime <= TapTime)
                    {
                        if (_lastTapTime >= 0.0f && time - _lastTapTime <= DoubleTapGap)
                        {
                            pressed = true;
                            _lastTapTime = -1.0f;
                        }
                        else
                            _lastTapTime = time;
                    }
                    break;
            }
            return new ControlValue { Axis = axis, Pressed = pressed };
        }

        public void Reset()
        {
            _rawDown = false;
            _lastTapTime = -1.0f;
        }
    }

    // The bindings of one control: every binding is read and the strongest wins the frame.
    public sealed class ControlEntryRuntime
    {
        public readonly List<ControlBindingRuntime> Bindings = new();
        public ControlScheme Scheme;

        public ControlEntryRuntime(ControlEntry? entry)
        {
            if (entry is null)
                return;
            foreach (ControlBinding binding in entry.Bindings)
                Bindings.Add(new ControlBindingRuntime(binding));
        }

        public ControlValue Evaluate(in InputStateData state, float time)
        {
            ControlValue best = new() { Binding = -1 };
            float bestMagnitude = -1.0f;
            for (int i = 0; i < Bindings.Count; i++)
            {
                ControlBindingRuntime binding = Bindings[i];
                ControlValue value = binding.Evaluate(state, time);
                if (Scheme != ControlScheme.Any && binding.Binding.Scheme != ControlScheme.Any && binding.Binding.Scheme != Scheme)
                    continue;
                float magnitude = value.Magnitude + (value.Pressed ? 2.0f : 0.0f);
                if (magnitude > bestMagnitude && (magnitude > 0.0f || best.Binding < 0))
                {
                    bestMagnitude = magnitude;
                    best = value;
                    best.Binding = magnitude > 0.0f ? i : -1;
                }
            }
            if (best.Binding < 0)
                best = new ControlValue { Binding = -1 };
            return best;
        }

        public void Reset()
        {
            foreach (ControlBindingRuntime binding in Bindings)
                binding.Reset();
        }
    }
}
