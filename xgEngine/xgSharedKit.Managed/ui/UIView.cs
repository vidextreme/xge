// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Collections;
using System.Text;
using System.Text.Json.Nodes;
using xg.math;

namespace xg.ui
{
    public struct UIViewOptions
    {
        // Higher ones are on top.
        public int Order;
        // The render view it is drawn in; 0 = the Game view.
        public ulong Target;
        // Editing: bindings show their preview values, nothing is called and it takes no input.
        public bool Preview;
        public bool Hidden;
        // Multiplies the scale; 0 = 1.
        public float Scale;
        // World and Texture documents show nothing until Place says where they are.
        public UISpace Space;
        // World: turns to the camera; shows from behind; isn't hidden by what is before it; bloom, fog and tone mapping
        // change it.
        public bool FaceCamera;
        public bool DoubleSided;
        public bool AlwaysOnTop;
        public bool AffectedByPost;
        // Reads the documents placed in this one, by GUID text; null for the built ones.
        public Func<string, UIDocumentData?>? Find;
    }

    // One document's elements inside a view: the view's own, one placed in it, or an item of a list.
    internal sealed class UIScope
    {
        private sealed class Binding
        {
            public UIElement Element = null!;
            public UIPropertyDef? Property;
            public string State = string.Empty;
            public bool Items;
            public UIBindingData Data = null!;
            public UIPath? Path;
            public UITemplate? Template;
            public object? Last;
            public bool Set;
            public bool Warned;
        }

        public readonly UIView View;
        public readonly UIDocumentData Data;
        public readonly UIScope? Parent;
        // The Document or List element it is in, and what that one overrides.
        public readonly UIElement? Owner;
        public readonly Dictionary<string, object?> Slots = new();
        public readonly Dictionary<string, UIElement> Elements = new();
        public readonly List<UIScope> Nested = new();
        public UIElement Root = null!;
        private readonly List<Binding> _bindings = new();

        public UIScope(UIView view, UIDocumentData data, UIScope? parent, UIElement? owner)
        {
            View = view;
            Data = data;
            Parent = parent;
            Owner = owner;
        }

        public void Build(uint parent, uint index, Dictionary<string, UIElement>? kept)
        {
            Root = Make(Data.Root, null, parent, index, kept, 0);
            foreach (UIElement element in Elements.Values)
                foreach (string name in UIDocumentData.ElementProperties)
                    if (element.Data.Values[name] is JsonValue value && value.TryGetValue(out string? id) && Elements.TryGetValue(id, out UIElement? target))
                        element.Set(UICatalog.Find(name)!.Id, (float)target.Native);
        }

        private UIElement Make(UIElementData data, UIElement? parent, uint nativeParent, uint index, Dictionary<string, UIElement>? kept, int depth)
        {
            UIElement? element = null;
            if (kept is not null && kept.TryGetValue(data.Id, out UIElement? old) && old.Type == data.Type)
                element = old;
            element ??= UIElement.Make(data.Type);
            element.View = View;
            element.Scope = this;
            element.Data = data;
            element.Parent = parent ?? Owner;
            element.Native = UINative.XG_UICreateElement(UINative.Engine, UINative.Module, View.Native, nativeParent, data.Type, index);
            Elements[data.Id] = element;
            View.Track(element);
            UINative.XG_UISetElementStyle(UINative.Engine, UINative.Module, View.Native, element.Native, View.Theme.HandleOf(StyleOf(data)));
            Apply(element, UIState.Normal, data.Values);
            foreach ((string name, JsonObject values) in data.States)
                if (View.Theme.TryState(name, out UIState state))
                    Apply(element, state, values);
            if (OverridesOf(data.Id) is { } overrides)
                Apply(element, UIState.Normal, overrides);
            Bind(element);
            for (int i = 0; i < data.Children.Count; i++)
                Make(data.Children[i], element, element.Native, (uint)i, kept, depth);
            if (data.Type == UIElementType.Document && data.Document.Length > 0 && !IsInside(data.Document) && View.FindDocument(data.Document) is { } inner)
            {
                UIScope scope = new(View, inner, this, element) { Guid = data.Document };
                Nested.Add(scope);
                scope.Build(element.Native, 0, null);
            }
            return element;
        }

        public string Guid = string.Empty;

        // A document can't be inside itself.
        private bool IsInside(string guid)
        {
            for (UIScope? at = this; at is not null; at = at.Parent)
                if (at.Guid == guid)
                    return true;
            return false;
        }

        private JsonObject? OverridesOf(string id) => Owner is { Type: UIElementType.Document } owner ? owner.Data.Overrides.GetValueOrDefault(id) : null;

        private string StyleOf(UIElementData data) =>
            OverridesOf(data.Id)?["style"] is JsonValue value && value.TryGetValue(out string? style) ? style : data.Style;

        private void Apply(UIElement element, UIState state, JsonObject values)
        {
            foreach ((string name, JsonNode? node) in values)
                if (UICatalog.Find(name) is { } property && property.Kind != UIValueKind.Element && View.Theme.TryRead(property, node, out UIValue value, out _))
                    element.Set(state, property.Id, value);
        }

        // The document's own value of one property, when it has one.
        public void ApplyValue(UIElement element, UIProperty property)
        {
            UIPropertyDef def = UICatalog.Get(property);
            JsonNode? node = OverridesOf(element.Id)?[def.Name] ?? element.Data.Values[def.Name];
            if (node is not null && View.Theme.TryRead(def, node, out UIValue value, out _))
                element.Set(property, value);
        }

        private void Bind(UIElement element)
        {
            foreach ((string name, UIBindingData data) in element.Data.Bindings)
            {
                Binding binding = new() { Element = element, Data = data, Path = UIPath.TryParse(data.From, out UIPath? path) ? path : null };
                if (name == "Items")
                    binding.Items = true;
                else if (name.StartsWith("State.", StringComparison.Ordinal))
                    binding.State = name[6..];
                else if (UICatalog.Find(name) is { } property)
                    binding.Property = property;
                else
                    continue;
                _bindings.Add(binding);
            }
            foreach (UIProperty id in new[] { UIProperty.Text, UIProperty.Placeholder })
            {
                UIPropertyDef property = UICatalog.Get(id);
                JsonNode? node = OverridesOf(element.Id)?[property.Name] ?? element.Data.Values[property.Name];
                if (!property.IsFor(element.Type) || element.Data.Bindings.ContainsKey(property.Name) || node is not JsonValue value
                    || !value.TryGetValue(out string? text) || text.IndexOf('{') < 0 && text.IndexOf('}') < 0)
                    continue;
                UITemplate template = UITemplate.Parse(text);
                if (template.HasValues)
                    _bindings.Add(new Binding { Element = element, Property = property, Template = template, Data = new UIBindingData() });
                else
                    element.Set(id, template.Plain);
            }
        }

        // What a slot holds: set here, else what the surrounding document gives it.
        public object? SlotValue(string name)
        {
            if (Slots.TryGetValue(name, out object? value))
                return value;
            if (Parent is null || Owner is null)
                return name == UISlotData.SelfName ? View.Self : null;
            return Parent.SlotValue(Owner.Data.Slots.GetValueOrDefault(name, name));
        }

        public void Refresh()
        {
            foreach (Binding binding in _bindings)
                if (binding.Element.IsValid)
                    Refresh(binding);
            foreach (UIScope scope in Nested)
                scope.Refresh();
            foreach (UIElement element in Elements.Values)
                if (element is ListView list)
                    UpdateList(list);
        }

        private void Refresh(Binding binding)
        {
            object? value;
            if (binding.Template is { } template)
            {
                StringBuilder text = new();
                foreach (UITemplate.Part part in template.Parts)
                    text.Append(part.Path is null ? part.Text
                        : UIMembers.TryRead(SlotValue(part.Path.Slot), part.Path, out object? read) ? UIMembers.ToText(read, part.Format)
                        : View.IsPreview ? "{" + part.Path.Members[^1] + "}" : string.Empty);
                value = text.ToString();
            }
            else if (binding.Path is null || !UIMembers.TryRead(SlotValue(binding.Path.Slot), binding.Path, out value))
                value = null;

            if (binding.Items)
            {
                if (binding.Element is ListView { FromCode: false } list)
                    list.SetItems(value as IList ?? (View.IsPreview ? PreviewItems(binding.Data.Preview) : null));
                return;
            }
            if (binding.State.Length > 0)
            {
                bool on = value is null ? (View.IsPreview ? binding.Data.Preview : binding.Data.Fallback) is JsonValue saved && saved.TryGetValue(out bool flag) && flag : UIMembers.Truth(value);
                if (binding.Set && binding.Last is bool was && was == on)
                    return;
                binding.Last = on;
                binding.Set = true;
                if (View.Theme.TryState(binding.State, out UIState state) && state is >= UIState.Custom0 and <= UIState.Custom7)
                    binding.Element.SetState(binding.State, on);
                return;
            }

            UIPropertyDef property = binding.Property!;
            UIValue shown;
            if (value is null || !UIMembers.TryToValue(property, value, out shown))
            {
                if (value is not null && !binding.Warned && !View.IsPreview)
                {
                    binding.Warned = true;
                    Debug.LogWarning($"[UI] {binding.Element}: {property.Name} can't show {binding.Data.From}, a {value.GetType().Name}");
                }
                JsonNode? instead = View.IsPreview ? binding.Data.Preview ?? binding.Data.Fallback : binding.Data.Fallback;
                if (instead is null || !View.Theme.TryRead(property, instead, out shown, out _))
                {
                    if (binding.Set && binding.Last is not null)
                    {
                        binding.Last = null;
                        binding.Element.Clear(property.Id);
                    }
                    return;
                }
            }
            if (binding.Set && binding.Last is UIValue last && last.Equals(shown))
                return;
            binding.Last = shown;
            binding.Set = true;
            binding.Element.Set(property.Id, shown);
        }

        private static IList? PreviewItems(JsonNode? preview) => preview is JsonValue value && value.TryGetValue(out int count) ? new object?[Math.Clamp(count, 0, 10000)] : null;

        // What the player set goes back to where a two-way binding reads it.
        public void WriteBack(UIElement element, object value)
        {
            string name = value is string ? nameof(UIProperty.Text) : nameof(UIProperty.Value);
            foreach (Binding binding in _bindings)
                if (ReferenceEquals(binding.Element, element) && binding.Data.TwoWay && binding.Property?.Name == name && binding.Path is { } path)
                {
                    if (!UIMembers.TryWrite(SlotValue(path.Slot), path, value) && !binding.Warned)
                    {
                        binding.Warned = true;
                        Debug.LogWarning($"[UI] {element}: {binding.Data.From} can't be written");
                    }
                    binding.Last = value is string text ? UIValue.Of(text) : UIValue.Of(value is bool on ? (on ? 1.0f : 0.0f) : (float)value);
                    binding.Set = true;
                }
        }

        private void UpdateList(ListView list)
        {
            if (!list.IsValid)
                return;
            if (!View.IsPreview || list.Count > 0)
                list.Set(UIProperty.ItemCount, (float)list.Count);
            UIElementInfo info = list.Info;
            int first = info.FirstItem, last = Math.Min(info.LastItem, list.Count - 1);
            UIDocumentData? document = list.Data.Document.Length > 0 && !IsInside(list.Data.Document) ? View.FindDocument(list.Data.Document) : null;
            foreach (int index in list.Items.Keys.ToArray())
            {
                UIScope scope = list.Items[index];
                if (document is not null && ReferenceEquals(scope.Data, document) && (index >= first && index <= last || index < list.Count && scope.Elements.Values.Any(e => e.IsFocused)))
                    continue;
                scope.Destroy();
                list.Items.Remove(index);
            }
            if (document is null || info.LastItem < info.FirstItem)
                return;
            string slot = document.Slots.FirstOrDefault(s => s.IsItem)?.Name ?? string.Empty;
            for (int index = first; index <= last; index++)
            {
                object? item = list.ItemAt(index);
                bool made = false;
                if (!list.Items.TryGetValue(index, out UIScope? scope))
                {
                    list.Items[index] = scope = new UIScope(View, document, this, list) { Guid = list.Data.Document };
                    scope.Build(list.Native, uint.MaxValue, null);
                    scope.Root.Set(UIProperty.ItemIndex, (float)index);
                    made = true;
                }
                if (slot.Length > 0 && (made || !ReferenceEquals(scope.Slots.GetValueOrDefault(slot), item) && !Equals(scope.Slots.GetValueOrDefault(slot), item)))
                {
                    scope.Slots[slot] = item;
                    made = true;
                }
                scope.Refresh();
                if (made)
                    list.Show(scope, index);
            }
        }

        public void Destroy()
        {
            uint root = Root.Native;
            Drop();
            if (View.Native != 0 && root != 0)
                UINative.XG_UIDestroyElement(UINative.Engine, UINative.Module, View.Native, root);
        }

        // The elements are gone or about to be.
        public void Drop()
        {
            foreach (UIScope scope in Nested)
                scope.Drop();
            foreach (UIElement element in Elements.Values)
            {
                if (element is ListView list)
                {
                    foreach (UIScope scope in list.Items.Values)
                        scope.Drop();
                    list.Items.Clear();
                }
                View.Untrack(element);
                element.Native = 0;
            }
            Nested.Clear();
            _bindings.Clear();
        }

        // By name; "Panel/Title" looks inside the document placed at Panel.
        public UIElement? Find(string name)
        {
            foreach (UIElement element in Elements.Values)
                if (element.Name == name)
                    return element;
            int slash = name.IndexOf('/');
            if (slash <= 0)
                return null;
            string outer = name[..slash];
            return Nested.FirstOrDefault(n => n.Owner!.Name == outer)?.Find(name[(slash + 1)..]);
        }

        public UIScope? InsideOf(UIElement element) => Nested.FirstOrDefault(n => ReferenceEquals(n.Owner, element));
    }

    // An open document: its elements, what fills its slots, and its events. A UI Document component owns one; code can open
    // its own with Create.
    public sealed unsafe class UIView : IDisposable
    {
        private readonly Dictionary<uint, UIElement> _byNative = new();
        private readonly Dictionary<(UIElement, UIProperty), Operation> _animations = new();
        private readonly Dictionary<string, object?> _slots = new();
        private UIViewOptions _options;
        private UIScope _scope = null!;
        private bool _inputOff;

        internal uint Native { get; private set; }
        internal string AssetGuid = string.Empty;
        internal object? Self;

        public UIDocumentData Data { get; private set; }
        public UITheme Theme { get; private set; }
        public bool IsOpen => Native != 0;
        public bool IsPreview => _options.Preview;
        public UIElement Root => _scope.Root;
        // Goes up when its elements were made again.
        public int Version { get; private set; }
        internal UIScope Scope => _scope;
        internal IEnumerable<UIElement> AllElements => _byNative.Values;

        // Back was pressed while it was on top. Without a listener, a document that closes on Back closes.
        public event Action? BackPressed;
        // Any event of any element: the element, its type and the new value.
        public event Action<UIElement, UIEventType, object?>? Event;
        internal event Action? CloseRequested;
        // An element's event that is a signal: where the element is, the signal and the element.
        internal event Action<UIScope, string, UIElement?>? Signaled;

        private UIView(UIDocumentData data, UITheme theme, in UIViewOptions options, object? self, string guid)
        {
            Data = data;
            Theme = theme;
            Self = self;
            AssetGuid = guid;
            _options = options;
            UIDocumentDescAbi desc = Desc();
            Native = UINative.Engine == 0 ? 0 : UINative.XG_UICreateDocument(UINative.Engine, UINative.Module, &desc);
            Build(null);
            UIRuntime.Views.Add(this);
        }

        public static UIView Create(UIDocumentData data, UITheme? theme = null, UIViewOptions options = default, object? self = null, string guid = "") =>
            new(data, theme ?? ThemeOf(data), options, self, guid);

        // Opens a built document; null when it can't be read.
        public static UIView? Open(UIDocumentRef document, UIViewOptions options = default) =>
            UIFiles.LoadDocument(document.Guid) is { } data ? new UIView(data, ThemeOf(data), options, null, document.Guid.ToString()) : null;

        public static UITheme ThemeOf(UIDocumentData data) => ResourceID.TryParse(data.Theme, out ResourceID id) && !id.File.IsZero ? UITheme.Load(id.File) : UITheme.Default;

        private UIDocumentDescAbi Desc()
        {
            UIDocumentFlags flags = UIDocumentFlags.None;
            if (_options.Hidden)
                flags |= UIDocumentFlags.Hidden;
            if (_options.Preview || _inputOff)
                flags |= UIDocumentFlags.NoInput;
            if (Data.Modal)
                flags |= UIDocumentFlags.Modal;
            if (Data.Pointer)
                flags |= UIDocumentFlags.Pointer;
            if (Data.GameTime)
                flags |= UIDocumentFlags.GameTime;
            if (Data.CloseOnBack)
                flags |= UIDocumentFlags.CloseOnBack;
            if (Data.RightToLeft)
                flags |= UIDocumentFlags.RightToLeft;
            if (Data.Scaling == UIScaling.FixedPixels)
                flags |= UIDocumentFlags.FixedPixels;
            if (_options.Space == UISpace.Texture)
                flags |= UIDocumentFlags.Texture;
            if (_options.Space == UISpace.World)
                flags |= UIDocumentFlags.World | (_options.FaceCamera ? UIDocumentFlags.FaceCamera : 0) | (_options.DoubleSided ? UIDocumentFlags.DoubleSided : 0)
                    | (_options.AlwaysOnTop ? UIDocumentFlags.AlwaysOnTop : 0) | (_options.AffectedByPost ? UIDocumentFlags.AffectedByPost : 0);
            return new UIDocumentDescAbi
            {
                Size = (uint)sizeof(UIDocumentDescAbi),
                Flags = flags,
                Order = _options.Order,
                ReferenceWidth = Data.ReferenceWidth,
                ReferenceHeight = Data.ReferenceHeight,
                Scale = _options.Scale,
                View = _options.Target,
            };
        }

        private void Build(Dictionary<string, UIElement>? kept)
        {
            _scope = new UIScope(this, Data, null, null) { Guid = AssetGuid };
            foreach ((string slot, object? value) in _slots)
                _scope.Slots[slot] = value;
            if (Native != 0)
                _scope.Build(0, 0, kept);
            else
                _scope.Root = UIElement.Make(Data.Root.Type);
            Version++;
            _scope.Refresh();
        }

        // Shows another state of the document or theme. Elements keep their objects, events and slots by id.
        public void Rebuild(UIDocumentData data, UITheme? theme = null)
        {
            Dictionary<string, UIElement> kept = new(_scope.Elements);
            Data = data;
            Theme = theme ?? Theme;
            _scope.Drop();
            UpdateDesc();
            Build(kept);
        }

        private void UpdateDesc()
        {
            UIDocumentDescAbi desc = Desc();
            if (Native != 0)
                UINative.XG_UISetDocument(UINative.Engine, UINative.Module, Native, &desc);
        }

        // Where a World or Texture document is. Call it again when that changes.
        public void Place(in UISurface surface)
        {
            UISurfaceDescAbi desc = new()
            {
                Size = (uint)sizeof(UISurfaceDescAbi),
                BlockedBy = surface.BlockedBy,
                MaxDistance = MathF.Max(surface.MaxDistance, 0.0f),
                PixelsPerMetre = Math.Clamp(surface.PixelsPerMetre, 1.0f, 100000.0f),
                Width = MathF.Max(surface.Size.x, 0.0f),
                Height = MathF.Max(surface.Size.y, 0.0f),
                Actor = surface.Actor.Value,
                Texture = surface.Texture.Guid,
                ToWorld = surface.ToWorld,
            };
            if (Native != 0)
                UINative.XG_UISetSurface(UINative.Engine, UINative.Module, Native, &desc);
        }

        public UIViewOptions Options
        {
            get => _options;
            set
            {
                _options = value;
                UpdateDesc();
            }
        }

        public bool Hidden
        {
            get => _options.Hidden;
            set
            {
                if (_options.Hidden == value)
                    return;
                _options.Hidden = value;
                UpdateDesc();
            }
        }

        // It stays on the screen but takes no input, while it closes.
        internal bool InputOff
        {
            get => _inputOff;
            set
            {
                if (_inputOff == value)
                    return;
                _inputOff = value;
                UpdateDesc();
            }
        }

        // An event an element only has in the file: the Finished of a Document.
        internal void Raise(UIElement element, string name, object? value)
        {
            if (!element.Data.Events.TryGetValue(name, out string? target))
                return;
            if (UISignal.TryParse(target, out string? signal))
                Signaled?.Invoke(element.Scope, signal, element);
            else if (UIPath.TryParse(target, out UIPath? path) && element.Scope.SlotValue(path.Slot) is { } filler && !UIMembers.TryCall(filler, path, element, value, out string? error))
                Debug.LogError($"[UI] {element}: {name} can't call {target}: {error}");
        }

        public T? Find<T>(string name) where T : UIElement => _scope.Find(name) as T;
        public UIElement? Find(string name) => _scope.Find(name);
        public T Get<T>(string name) where T : UIElement => Find<T>(name) ?? throw new KeyNotFoundException($"The document has no {typeof(T).Name} \"{name}\"");
        public UIElement? FindById(string id) => _scope.Elements.GetValueOrDefault(id);

        // Fills a slot: an actor, a component of one, or any object for an item slot. null empties it.
        public void SetSlot(string name, object? value)
        {
            _slots[name] = value;
            _scope.Slots[name] = value;
        }

        public void Refresh() => _scope.Refresh();

        // The size in UI pixels, and how many pixels of the view one is.
        public (float Width, float Height, float Scale) Size
        {
            get
            {
                float width = 0.0f, height = 0.0f, scale = 1.0f;
                UINative.XG_UIGetDocumentSize(UINative.Engine, UINative.Module, Native, &width, &height, &scale);
                return (width, height, scale);
            }
        }

        // The topmost element at a point in UI pixels.
        public UIElement? HitTest(float x, float y, bool blocking = false) =>
            _byNative.GetValueOrDefault(UINative.XG_UIHitTest(UINative.Engine, UINative.Module, Native, x, y, blocking ? 1 : 0));

        // Input from code, as if a device had sent it to this document only.
        public void SendPointer(UIPointer pointer) => UINative.XG_UISendPointer(UINative.Engine, UINative.Module, Native, &pointer);
        public void SendCommand(UICommand command) => UINative.XG_UISendCommand(UINative.Engine, UINative.Module, Native, command);
        public void SendText(string text) => UINative.XG_UISendText(UINative.Engine, UINative.Module, Native, text);
        public void ClearFocus() => UINative.XG_UISetFocus(UINative.Engine, UINative.Module, Native, 0);

        // Shows an element as if it were in a state, whatever the input does; "Normal" ends it.
        public bool ShowState(UIElement element, string state)
        {
            if (!Theme.TryState(state, out UIState shown))
                return false;
            UINative.XG_UISetShownState(UINative.Engine, UINative.Module, Native, element.Native, shown);
            return true;
        }

        public void Dispose()
        {
            if (Native == 0)
                return;
            _scope.Drop();
            foreach (Operation operation in _animations.Values.ToArray())
                operation.Finish(OperationStatus.Canceled, null);
            _animations.Clear();
            UINative.XG_UIDestroyDocument(UINative.Engine, UINative.Module, Native);
            Native = 0;
            UIRuntime.Views.Remove(this);
        }

        internal UIDocumentData? FindDocument(string guid) =>
            _options.Find is { } find ? find(guid) : ResourceID.TryParse(guid, out ResourceID id) ? UIFiles.LoadDocument(id.File) : null;

        internal void Track(UIElement element)
        {
            if (element.Native != 0)
                _byNative[element.Native] = element;
        }

        internal void Untrack(UIElement element) => _byNative.Remove(element.Native);
        internal UIElement? FindNative(uint native) => _byNative.GetValueOrDefault(native);

        internal Operation StartAnimation(UIElement element, UIProperty property)
        {
            EndAnimation(element, property, OperationStatus.Canceled);
            return _animations[(element, property)] = new Operation();
        }

        internal void EndAnimation(UIElement element, UIProperty property, OperationStatus status)
        {
            if (_animations.Remove((element, property), out Operation? operation))
                operation.Finish(status, null);
        }

        internal void Dispatch(UIEventType type, uint native, float value)
        {
            if (type == UIEventType.Back)
            {
                BackPressed?.Invoke();
                if (Data.CloseOnBack)
                    CloseRequested?.Invoke();
                return;
            }
            if (FindNative(native) is not { } element)
                return;
            if (type == UIEventType.AnimationEnd)
            {
                EndAnimation(element, (UIProperty)value, OperationStatus.Succeeded);
                return;
            }
            object? changed = element.OnEvent(type, value);
            if (changed is not null && type != UIEventType.Submit)
                element.Scope.WriteBack(element, changed);
            string name = NameOf(type);
            if (name.Length > 0)
                Raise(element, name, changed);
            Event?.Invoke(element, type, changed);
        }

        // As a document's events are called.
        public static string NameOf(UIEventType type) => type switch
        {
            UIEventType.Click => "Click",
            UIEventType.ValueChanged or UIEventType.TextChanged => "Changed",
            UIEventType.Submit => "Submit",
            UIEventType.HoverStart => "Hover",
            UIEventType.FocusStart => "Focus",
            _ => string.Empty,
        };

        // A Document's own graph ended it with Close UI.
        public const string Finished = "Finished";

        public static string[] EventsOf(UIElementType type) => type switch
        {
            UIElementType.Button => new[] { "Click", "Hover", "Focus" },
            UIElementType.Slider or UIElementType.Toggle => new[] { "Changed", "Hover", "Focus" },
            UIElementType.Input => new[] { "Changed", "Submit", "Hover", "Focus" },
            UIElementType.Document => new[] { Finished },
            _ => Array.Empty<string>(),
        };

        // ------------------------------------------------------------
        // Follow
        // ------------------------------------------------------------

        internal void UpdateFollow()
        {
            foreach (UIElement element in _scope.Elements.Values)
                if (_options.Space == UISpace.Screen && element.Data.Follow is { } follow && element.IsValid && !IsPreview)
                {
                    Actor? actor = _scope.SlotValue(follow.Slot) switch { Actor a => a, Component c => c.Actor, _ => null };
                    bool shown = TryProject(actor, follow, out float x, out float y);
                    if (shown)
                    {
                        UIElementInfo info = element.Info;
                        element.Set(UIProperty.OffsetX, x - info.X - info.Width * 0.5f);
                        element.Set(UIProperty.OffsetY, y - info.Y - info.Height * 0.5f);
                    }
                    element.Set(UIProperty.Opacity, shown ? 1.0f : 0.0f);
                }
        }

        private bool TryProject(Actor? actor, UIFollowData follow, out float x, out float y)
        {
            x = y = 0.0f;
            ActorID camera = Camera.Main;
            if (actor?.Transform is not { } place || !actor.ActiveInHierarchy || camera.Value == 0 || !ComponentData.TryGet(camera, out CameraData lens))
                return false;
            Span<TransformData> poses = stackalloc TransformData[1];
            if (Transform.GetWorlds([camera], poses) != 1)
                return false;
            TransformData eye = poses[0];
            (float width, float height, _) = Size;
            if (width <= 0.0f || height <= 0.0f)
                return false;
            Vector3 at = new(place.World.PositionX, place.World.PositionY, place.World.PositionZ);
            Vector3 offset = new(at.x + follow.OffsetX - eye.PositionX, at.y + follow.OffsetY - eye.PositionY, at.z + follow.OffsetZ - eye.PositionZ);
            Camera.ViewBasis(eye, out Vector3 forward, out Vector3 up);
            Vector3 right = Vector3.Cross(up, forward);
            float depth = Vector3.Dot(offset, forward);
            if (depth <= lens.Near)
                return false;
            float aspect = width / height;
            float half = lens.Projection == CameraProjection.Orthographic ? lens.OrthographicSize : depth * MathF.Tan(lens.VerticalFovRadians(aspect) * 0.5f);
            x = (Vector3.Dot(offset, right) / (half * aspect) * 0.5f + 0.5f) * width;
            y = (0.5f - Vector3.Dot(offset, up) / half * 0.5f) * height;
            if (!follow.HideBehind)
                return true;
            float distance = MathF.Sqrt(Vector3.Dot(offset, offset));
            Vector3 origin = new(eye.PositionX, eye.PositionY, eye.PositionZ);
            return !Physics.Raycast(origin, offset * (1.0f / distance), out PhysicsHit hit, distance) || hit.Actor.Value == actor.ID.Value || hit.Distance > distance - 0.05f;
        }
    }
}
