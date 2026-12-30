// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
using System.Runtime.CompilerServices;
using xg.math;

namespace xg
{
    public enum ControlActionState : byte
    {
        // Went down this frame.
        OnDown,
        // Still down.
        OnHeld,
        // Went up this frame.
        OnUp,
    }

    // Exclusive: profiles below it on the stack read as released while it is active. Shared: they keep reading.
    public enum ControlMode : byte
    {
        Exclusive,
        Shared,
    }

    public readonly struct ControlContextAction
    {
        public ControlContextAction(ControlActionState state, float value, Vector2 axis, float duration)
        {
            State = state;
            Value = value;
            Axis = axis;
            Duration = duration;
        }

        public ControlActionState State { get; }
        public float Value { get; }
        public Vector2 Axis { get; }
        // Seconds since the control went down.
        public float Duration { get; }
    }

    public readonly struct ControlContextAxis
    {
        public ControlContextAxis(ControlActionState state, Vector2 axis)
        {
            State = state;
            Axis = axis;
        }

        public ControlActionState State { get; }
        public Vector2 Axis { get; }
        public float Value => Axis.x;
    }

    // Undoes one Bind* call; Dispose more than once is harmless.
    public readonly struct ControlSubscription : IDisposable
    {
        private readonly ControlProfileBase? _profile;
        private readonly object? _handler;

        internal ControlSubscription(ControlProfileBase profile, object handler)
        {
            _profile = profile;
            _handler = handler;
        }

        public void Dispose() => _profile?.Unbind(_handler);
    }

    // Pops its profile when disposed: using var _ = profile.Push(ControlMode.Exclusive);
    public readonly struct ControlActivation : IDisposable
    {
        private readonly ControlProfileBase? _profile;

        internal ControlActivation(ControlProfileBase profile) => _profile = profile;

        public void Dispose() => _profile?.Pop();
    }

    // The non-generic part of a profile: per-control state, evaluation and callbacks. ControlSystem keeps the stack.
    public abstract class ControlProfileBase
    {
        private sealed class Handler
        {
            public int Index;
            public object Callback = null!;
            public int Kind;
            public bool WasAttached;
        }

        private const int KindAction = 0, KindAxis = 1, KindPressed = 2, KindReleased = 3, KindHeld = 4;

        private ControlEntryRuntime[] _entries = Array.Empty<ControlEntryRuntime>();
        private ControlValue[] _values = Array.Empty<ControlValue>();
        private bool[] _down = Array.Empty<bool>();
        private bool[] _wasDown = Array.Empty<bool>();
        private bool[] _axisActive = Array.Empty<bool>();
        private float[] _downSince = Array.Empty<float>();
        // Buttons that were already down when the profile began to read. They count once they were released.
        private bool[] _held = Array.Empty<bool>();
        private bool _wasLive;
        // Of a modal UI Document: it reads what that holds back from the game.
        internal bool OfTop;
        private bool[] _warned = Array.Empty<bool>();
        private readonly List<Handler> _handlers = new();
        private bool _dispatching;
        private bool _inactiveWarned;

        internal ControlMode Mode;
        internal bool Active;

        public ControlProfileData Data { get; private set; } = new();
        public string Name { get; set; } = string.Empty;

        // Restricts every control to bindings of one scheme (Any = all).
        public ControlScheme Scheme
        {
            get => _scheme;
            set
            {
                _scheme = value;
                foreach (ControlEntryRuntime entry in _entries)
                    entry.Scheme = value;
            }
        }
        private ControlScheme _scheme;

        // The gamepad slot (0-3) this profile reads, for local multiplayer; -1 (the default) reads every pad and keeps the
        // strongest. Load the same asset once per player and give each its slot; push them Shared so both stay live.
        public int Gamepad
        {
            get => _gamepad;
            set
            {
                if (value < -1 || value >= InputStateData.MaxGamepads)
                    throw new ArgumentOutOfRangeException(nameof(value), value, $"A gamepad slot is -1 (any) or 0-{InputStateData.MaxGamepads - 1}.");
                _gamepad = value;
            }
        }
        private int _gamepad = -1;

        // False leaves the keyboard and mouse to other players.
        public bool UseKeyboardMouse { get; set; } = true;

        // True when the assigned pad is plugged in (any pad when Gamepad is -1).
        public bool GamepadConnected => _gamepad < 0 ? Input.State.GamepadCount > 0 : Input.GamepadConnected(_gamepad);

        public bool IsActive => Active;

        protected abstract string[] ControlNames { get; }

        public void Load(ControlProfileData data)
        {
            Data = data;
            string[] names = ControlNames;
            _entries = new ControlEntryRuntime[names.Length];
            for (int i = 0; i < names.Length; i++)
                _entries[i] = new ControlEntryRuntime(data.Find(names[i])) { Scheme = _scheme };
            _values = new ControlValue[names.Length];
            _down = new bool[names.Length];
            _wasDown = new bool[names.Length];
            _axisActive = new bool[names.Length];
            _downSince = new float[names.Length];
            _held = new bool[names.Length];
            _warned = new bool[names.Length];
        }

        public ControlActivation Push(ControlMode mode = ControlMode.Exclusive)
        {
            Mode = mode;
            ControlSystem.Push(this);
            return new ControlActivation(this);
        }

        public void Pop() => ControlSystem.Remove(this);

        // The bindings of a control, for tools.
        public IReadOnlyList<ControlBindingRuntime> BindingsOf(int index) => (uint)index < (uint)_entries.Length ? _entries[index].Bindings : Array.Empty<ControlBindingRuntime>();

        protected bool IsDownAt(int index) => Read(index) && _down[index];
        protected bool PressedAt(int index) => Read(index) && _down[index] && !_wasDown[index];
        protected bool ReleasedAt(int index) => Read(index) && !_down[index] && _wasDown[index];
        protected Vector2 AxisAt(int index) => Read(index) ? _values[index].Axis : default;
        protected ControlValue ValueAt(int index) => Read(index) ? _values[index] : default;

        private bool Read(int index)
        {
            if ((uint)index >= (uint)_entries.Length)
                return false;
            ControlSystem.Tick();
            if (!Active && !_inactiveWarned)
            {
                _inactiveWarned = true;
                Debug.LogWarning($"[Controls] {DisplayName} is read but not active; call Push() first.");
            }
            return true;
        }

        private string DisplayName => Name.Length > 0 ? Name : GetType().Name;

        protected ControlSubscription BindAt(int index, object callback, int kind)
        {
            if ((uint)index >= (uint)_entries.Length)
                return default;
            if (_entries[index].Bindings.Count == 0 && !_warned[index])
            {
                _warned[index] = true;
                Debug.LogWarning($"[Controls] {DisplayName}: {ControlNames[index]} has no bindings in the profile.");
            }
            _handlers.Add(new Handler { Index = index, Callback = callback, Kind = kind, WasAttached = callback is Delegate d && d.Target is Component { IsAttached: true } });
            return new ControlSubscription(this, callback);
        }

        protected ControlSubscription BindActionAt(int index, Action<ControlContextAction> callback) => BindAt(index, callback, KindAction);
        protected ControlSubscription BindAxisAt(int index, Action<ControlContextAxis> callback) => BindAt(index, callback, KindAxis);
        protected ControlSubscription BindPressedAt(int index, Action callback) => BindAt(index, callback, KindPressed);
        protected ControlSubscription BindReleasedAt(int index, Action callback) => BindAt(index, callback, KindReleased);
        protected ControlSubscription BindHeldAt(int index, Action callback) => BindAt(index, callback, KindHeld);

        internal void Unbind(object? callback)
        {
            if (callback is null)
                return;
            int i = _handlers.FindIndex(h => ReferenceEquals(h.Callback, callback));
            if (i < 0)
                return;
            if (_dispatching)
                _handlers[i].Callback = null!;
            else
                _handlers.RemoveAt(i);
        }

        public void UnbindAll()
        {
            if (_dispatching)
                foreach (Handler handler in _handlers)
                    handler.Callback = null!;
            else
                _handlers.Clear();
        }

        // before: the state of the last frame, when there was one.
        internal void Evaluate(in InputStateData state, bool live, float time, in InputStateData? before = null)
        {
            InputStateData own = !live ? default : _gamepad >= 0 || !UseKeyboardMouse ? state.Filtered(_gamepad, UseKeyboardMouse) : state;
            if (live && !_wasLive && before is { } last)
            {
                InputStateData old = _gamepad >= 0 || !UseKeyboardMouse ? last.Filtered(_gamepad, UseKeyboardMouse) : last;
                for (int i = 0; i < _entries.Length; i++)
                {
                    _held[i] = IsButton(i, _entries[i].Evaluate(old, time));
                    _entries[i].Reset();
                }
            }
            _wasLive = live;
            for (int i = 0; i < _entries.Length; i++)
            {
                _wasDown[i] = _down[i];
                ControlValue value = _entries[i].Evaluate(own, time);
                if (_held[i] && IsButton(i, value))
                    value = new ControlValue { Binding = -1 };
                else
                    _held[i] = false;
                _values[i] = value;
                _down[i] = value.Pressed;
                if (_down[i] && !_wasDown[i])
                    _downSince[i] = time;
            }
            if (!live)
                foreach (ControlEntryRuntime entry in _entries)
                    entry.Reset();
        }

        private bool IsButton(int index, in ControlValue value) =>
            value.Pressed && value.Binding >= 0 && value.Binding < _entries[index].Bindings.Count && _entries[index].Bindings[value.Binding].Binding.Type == ControlBindingType.Button;

        // By the control's name, for what is set up without code.
        public bool IsPressed(string control) => IndexOf(control) is >= 0 and int index && PressedAt(index);
        public bool IsDown(string control) => IndexOf(control) is >= 0 and int index && IsDownAt(index);
        public ControlSubscription BindPressed(string control, Action callback) => BindPressedAt(IndexOf(control), callback);
        public ControlSubscription BindReleased(string control, Action callback) => BindReleasedAt(IndexOf(control), callback);
        private int IndexOf(string control) => Array.IndexOf(ControlNames, control);
        public IReadOnlyList<string> Controls => ControlNames;

        internal void Popped() => _wasLive = false;

        internal void Dispatch(float time)
        {
            if (_handlers.Count == 0)
                return;
            _dispatching = true;
            try
            {
                for (int h = 0; h < _handlers.Count; h++)
                {
                    Handler handler = _handlers[h];
                    if (handler.Callback is null)
                        continue;
                    if (handler.WasAttached && handler.Callback is Delegate { Target: Component { IsAttached: false } })
                    {
                        handler.Callback = null!;
                        continue;
                    }
                    int i = handler.Index;
                    bool down = _down[i], was = _wasDown[i];
                    Vector2 axis = _values[i].Axis;
                    try
                    {
                        switch (handler.Kind)
                        {
                            case KindAction:
                                if (down || was)
                                {
                                    ControlActionState state = down && !was ? ControlActionState.OnDown : down ? ControlActionState.OnHeld : ControlActionState.OnUp;
                                    ((Action<ControlContextAction>)handler.Callback)(new ControlContextAction(state, axis.Length(), axis, time - _downSince[i]));
                                }
                                break;
                            case KindAxis:
                            {
                                bool nonZero = axis.x != 0.0f || axis.y != 0.0f;
                                if (nonZero || _axisActive[i])
                                {
                                    ControlActionState state = nonZero && !_axisActive[i] ? ControlActionState.OnDown : nonZero ? ControlActionState.OnHeld : ControlActionState.OnUp;
                                    ((Action<ControlContextAxis>)handler.Callback)(new ControlContextAxis(state, axis));
                                }
                                break;
                            }
                            case KindPressed:
                                if (down && !was)
                                    ((Action)handler.Callback)();
                                break;
                            case KindReleased:
                                if (!down && was)
                                    ((Action)handler.Callback)();
                                break;
                            case KindHeld:
                                if (down)
                                    ((Action)handler.Callback)();
                                break;
                        }
                    }
                    catch (Exception e)
                    {
                        Debug.LogException(e);
                    }
                }
            }
            finally
            {
                _dispatching = false;
                _handlers.RemoveAll(h => h.Callback is null);
            }
            for (int i = 0; i < _axisActive.Length; i++)
                _axisActive[i] = _values[i].Axis.x != 0.0f || _values[i].Axis.y != 0.0f;
        }
    }

    // The controls of a Control Profile (.xck) by name, without its enum.
    public sealed class ControlProfile : ControlProfileBase
    {
        private string[] _names = Array.Empty<string>();

        protected override string[] ControlNames => _names;

        public ControlProfile(ControlProfileData data)
        {
            _names = data.Controls.Select(c => c.Key).ToArray();
            Load(data);
        }

        // The built profile, or null when it isn't built.
        public static ControlProfile? Open(ResourceGUID profile) =>
            ControlProfileFiles.Read(profile) is { } data ? new ControlProfile(data) { Name = ScriptNames.Last(data.EnumName) } : null;
    }

    internal static class ScriptNames
    {
        // "Game.UIControl" -> "UIControl".
        public static string Last(string name) => name[(name.LastIndexOfAny(['.', '+']) + 1)..];
    }

    // A set of controls named by TEnum's members, read from a Control Profile (.xck). Bind callbacks or poll, then
    // Push() to make it active.
    public class ControlProfile<TEnum> : ControlProfileBase where TEnum : unmanaged, Enum
    {
        private static readonly string[] _names = Enum.GetNames<TEnum>();
        private static readonly TEnum[] _values = Enum.GetValues<TEnum>();
        private static readonly bool _direct = IsDirect();
        private static readonly Dictionary<long, int> _lookup = BuildLookup();

        protected override string[] ControlNames => _names;

        public ControlProfile()
        {
            Load(new ControlProfileData { EnumName = typeof(TEnum).FullName ?? typeof(TEnum).Name });
        }

        public ControlProfile(ControlProfileData data) => Load(data);

        // Loads a built profile (Library/Data/Controls/<guid>.xdk). A missing or unreadable file gives an empty profile
        // and a warning.
        public static ControlProfile<TEnum> Load(AssetReference profile) => Load<ControlProfile<TEnum>>(profile);

        public static T Load<T>(AssetReference profile) where T : ControlProfile<TEnum>, new()
        {
            T result = new() { Name = typeof(TEnum).Name };
            if (profile.Guid.IsZero)
            {
                Debug.LogWarning($"[Controls] No control profile assigned for {typeof(TEnum).Name}.");
                return result;
            }
            ControlProfileData? data = ControlProfileFiles.Read(profile.Guid);
            if (data is null)
            {
                Debug.LogWarning($"[Controls] Control profile {profile.Guid} for {typeof(TEnum).Name} isn't built or can't be read.");
                return result;
            }
            result.Load(data);
            return result;
        }

        public static ControlProfile<TEnum> FromJSON(string text) => new(ControlProfileData.Parse(text) ?? new ControlProfileData());

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static long ToInt64(TEnum value) => Unsafe.SizeOf<TEnum>() switch
        {
            1 => Unsafe.As<TEnum, byte>(ref value),
            2 => Unsafe.As<TEnum, short>(ref value),
            4 => Unsafe.As<TEnum, int>(ref value),
            _ => Unsafe.As<TEnum, long>(ref value),
        };

        private static bool IsDirect()
        {
            for (int i = 0; i < _values.Length; i++)
                if (ToInt64(_values[i]) != i)
                    return false;
            return true;
        }

        private static Dictionary<long, int> BuildLookup()
        {
            Dictionary<long, int> lookup = new();
            for (int i = 0; i < _values.Length; i++)
                lookup.TryAdd(ToInt64(_values[i]), i);
            return lookup;
        }

        public static int IndexOf(TEnum id)
        {
            long value = ToInt64(id);
            if (_direct)
                return value >= 0 && value < _values.Length ? (int)value : -1;
            return _lookup.TryGetValue(value, out int index) ? index : -1;
        }

        public ControlSubscription BindAction(TEnum id, Action<ControlContextAction> callback) => BindActionAt(IndexOf(id), callback);
        public ControlSubscription BindAxis(TEnum id, Action<ControlContextAxis> callback) => BindAxisAt(IndexOf(id), callback);
        public ControlSubscription BindPressed(TEnum id, Action callback) => BindPressedAt(IndexOf(id), callback);
        public ControlSubscription BindReleased(TEnum id, Action callback) => BindReleasedAt(IndexOf(id), callback);
        public ControlSubscription BindHeld(TEnum id, Action callback) => BindHeldAt(IndexOf(id), callback);

        public bool Down(TEnum id) => IsDownAt(IndexOf(id));
        public bool Pressed(TEnum id) => PressedAt(IndexOf(id));
        public bool Released(TEnum id) => ReleasedAt(IndexOf(id));
        public Vector2 Axis2(TEnum id) => AxisAt(IndexOf(id));
        public float Axis1(TEnum id) => AxisAt(IndexOf(id)).x;
        public ControlValue Value(TEnum id) => ValueAt(IndexOf(id));
    }

    public static class ControlProfileFiles
    {
        // The editor file and the built runtime file (Library/Data/Controls/<guid>.xdk: one item whose CCJS chunk holds
        // the profile JSON without the meta).
        public const string Extension = ".xck";
        public const string DataExtension = "xdk";
        public const string JSONChunkName = "CCJS";

        public static uint JSONChunk => (uint)('C' | ('C' << 8) | ('J' << 16) | ('S' << 24));

        public static ControlProfileData? Read(ResourceGUID guid)
        {
            byte[]? bytes = Resources.ReadFile(guid, DataExtension);
            if (bytes is null || Resources.ValidateChunkFile(bytes) != ChunkFileStatus.Valid || !Prefab.TryFirstItem(bytes, out ResourceGUID item)
                || !Resources.FindChunk(bytes, item, JSONChunk, out ulong offset, out ulong size))
                return null;
            return ControlProfileData.Parse(System.Text.Encoding.UTF8.GetString(bytes, (int)offset, (int)size));
        }
    }

    // The active profiles, top of the stack first. Evaluates once per engine frame, before component updates, and
    // runs the callbacks.
    public static class ControlSystem
    {
        private static readonly List<ControlProfileBase> _stack = new();
        private static readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        private static ulong _frame = ulong.MaxValue;
        private static bool _ticking;
        private static InputStateData _before;
        private static InputStateData _topBefore;
        private static bool _hasBefore;

        public static IReadOnlyList<ControlProfileBase> Stack => _stack;

        // Seconds since the system started; interaction timings use it.
        public static float Time => (float)_clock.Elapsed.TotalSeconds;

        internal static void Push(ControlProfileBase profile)
        {
            _stack.Remove(profile);
            _stack.Add(profile);
            profile.Active = true;
        }

        internal static void Remove(ControlProfileBase profile)
        {
            if (!_stack.Remove(profile))
                return;
            profile.Active = false;
            profile.Popped();
        }

        // Evaluates once per engine frame; later calls in the same frame return at once.
        public static void Tick()
        {
            ref readonly InputStateData state = ref Input.State;
            if (_ticking || state.Frame == _frame)
                return;
            _frame = state.Frame;
            Evaluate(state, Time, Input.TopState);
        }

        // Evaluates with a given state and time, whatever the frame (tests and tools).
        public static void Evaluate(in InputStateData state, float time) => Evaluate(state, time, state);

        private static void Evaluate(in InputStateData state, float time, in InputStateData top)
        {
            _frame = state.Frame;
            _ticking = true;
            try
            {
                bool live = (state.Flags & InputStateFlags.GameBlocked) == 0;
                ControlProfileBase[] profiles = _stack.ToArray();
                for (int i = profiles.Length - 1; i >= 0; i--)
                {
                    bool ofTop = profiles[i].OfTop;
                    profiles[i].Evaluate(ofTop ? top : state, live, time, _hasBefore ? ofTop ? _topBefore : _before : null);
                    if (profiles[i].Mode == ControlMode.Exclusive)
                        live = false;
                }
                _before = state;
                _topBefore = top;
                _hasBefore = true;
                for (int i = profiles.Length - 1; i >= 0; i--)
                    profiles[i].Dispatch(time);
            }
            finally
            {
                _ticking = false;
            }
        }

        // Whether a control of that name went down in one of the active profiles this frame.
        public static bool IsPressed(string control)
        {
            for (int i = _stack.Count - 1; i >= 0; i--)
                if (_stack[i].IsPressed(control))
                    return true;
            return false;
        }

        public static void Clear()
        {
            _hasBefore = false;
            foreach (ControlProfileBase profile in _stack)
            {
                profile.Active = false;
                profile.Popped();
                profile.UnbindAll();
            }
            _stack.Clear();
            _frame = ulong.MaxValue;
        }
    }
}
