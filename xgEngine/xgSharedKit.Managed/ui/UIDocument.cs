// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.Json.Nodes;

namespace xg.ui
{
    // Fills a field of a component next to a UI Document with the element of that name (the field's own name without one).
    // OnUIReady() is called on the actor's components once they are filled.
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class UIElementAttribute : Attribute
    {
        public string Name { get; }
        public UIElementAttribute(string name = "") => Name = name;
    }

    // Which actors fill the slots of a component's document, by slot name.
    public sealed class UISlotBindings : ISerializedValue
    {
        public Dictionary<string, ActorRef> Actors { get; } = new();

        public JsonNode WriteJSON()
        {
            JsonObject json = new();
            foreach ((string name, ActorRef actor) in Actors.OrderBy(a => a.Key, StringComparer.Ordinal))
                json[name] = actor.WriteJSON();
            return json;
        }

        public void ReadJSON(JsonNode node)
        {
            Actors.Clear();
            foreach ((string name, JsonNode? saved) in node as JsonObject ?? new JsonObject())
                if (saved is not null)
                {
                    ActorRef actor = new();
                    actor.ReadJSON(saved);
                    Actors[name] = actor;
                }
        }

        public override string ToString() => $"{Actors.Count} slot(s)";
    }

    // Shows a UI Document over the Game view.
    [ScriptHosted]
    [ComponentDescription("Shows a UI Document (.xui) over the Game view: which theme it uses, what it is on top of, and which actors fill its slots.")]
    [ComponentIcon("UIDocument")]
    public sealed class UIDocument : Component
    {
        [Tooltip("The UI Document to show")]
        public UIDocumentRef Document;
        [Tooltip("None = the document's own theme, else the project's")]
        public UIThemeRef Theme;
        [Tooltip("Higher ones are on top. Of the same order, the one opened last")]
        public int Order;
        [Tooltip("Shows it when the game starts or the actor is spawned")]
        public bool OpenOnStart = true;
        [Tooltip("The actors the document reads from and calls")]
        public UISlotBindings Slots = new();

        private readonly Dictionary<string, object?> _set = new();
        private bool _open;
        private bool _started;
        private UIDocumentRef _shown;
        private UIThemeRef _shownTheme;
        private bool _failed;

        // The open document, or null while it is closed.
        public UIView? View { get; private set; }
        public bool IsOpen => View is not null && !View.IsPreview;

        public event Action? Opened;
        public event Action? Closed;

        // Shows it now. The elements are there when this returns.
        public UIView? Open()
        {
            _started = true;
            _open = true;
            Sync(false);
            return View;
        }

        public void Close()
        {
            _started = true;
            _open = false;
            Drop();
        }

        public void SetSlot(string name, object? value)
        {
            _set[name] = value;
            View?.SetSlot(name, value);
        }

        public T Get<T>(string name) where T : UIElement => (View ?? Open() ?? throw new InvalidOperationException("The UI Document isn't open")).Get<T>(name);
        public T? Find<T>(string name) where T : UIElement => View?.Find<T>(name);

        protected override void OnAttached()
        {
            if (!UIRuntime.Documents.Contains(this))
                UIRuntime.Documents.Add(this);
        }

        protected override void OnDetached()
        {
            UIRuntime.Documents.Remove(this);
            Drop();
        }

        protected override void OnDeactivated() => Drop();

        internal void Retry() => _failed = false;

        internal void Sync(bool edit)
        {
            if (!IsAttached)
                return;
            if (!_started && !edit)
            {
                _started = true;
                _open = OpenOnStart;
            }
            if (!_shown.Equals(Document))
                _failed = false;
            bool wanted = (edit ? OpenOnStart : _open) && Actor.ActiveInHierarchy && !Document.IsNone && !_failed;
            if (View is { } view && (!wanted || view.IsPreview != edit || !_shown.Equals(Document) || !_shownTheme.Equals(Theme)))
                Drop();
            if (!wanted)
                return;
            if (View is null)
                Make(edit);
            else if (View.Options.Order != Order)
                View.Options = View.Options with { Order = Order };
            if (edit && View is not null)
                foreach (string name in Slots.Actors.Keys)
                    Fill(name);
        }

        private void Fill(string name)
        {
            if (!_set.ContainsKey(name) && Slots.Actors.TryGetValue(name, out ActorRef? actor))
                View!.SetSlot(name, actor.Actor);
        }

        private void Make(bool edit)
        {
            _shown = Document;
            _shownTheme = Theme;
            if (UIFiles.LoadDocument(Document.Guid) is not { } data)
            {
                _failed = true;
                return;
            }
            UITheme theme = Theme.IsNone ? UIView.ThemeOf(data) : UITheme.Load(Theme.Guid);
            View = UIView.Create(data, theme, new UIViewOptions { Order = Order, Preview = edit }, Actor, Document.Guid.ToString());
            foreach (string name in Slots.Actors.Keys)
                Fill(name);
            foreach ((string name, object? value) in _set)
                View.SetSlot(name, value);
            View.CloseRequested += Close;
            View.Refresh();
            if (edit)
                return;
            foreach (UISlotData slot in data.Slots)
                if (slot.Required && !slot.IsItem && !slot.IsSelf && !_set.ContainsKey(slot.Name) && Slots.Actors.GetValueOrDefault(slot.Name)?.IsSet != true)
                    Debug.LogWarning($"[UI] {Actor.Name}: nothing fills the slot {slot.Name} of its UI Document");
            NotifyReady();
            Opened?.Invoke();
        }

        [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Project scripts are kept whole (xge.Player.targets).")]
        private void NotifyReady()
        {
            const BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
            foreach (object component in Actor.Components.ToArray())
            {
                MethodInfo? ready = null;
                for (Type? type = component.GetType(); type is not null && type != typeof(Component) && type != typeof(object); type = type.BaseType)
                {
                    ready ??= type.GetMethod("OnUIReady", any, Type.EmptyTypes);
                    foreach (FieldInfo field in type.GetFields(any))
                    {
                        if (field.GetCustomAttribute<UIElementAttribute>() is not { } wanted)
                            continue;
                        string name = wanted.Name.Length > 0 ? wanted.Name : field.Name.TrimStart('_');
                        UIElement? element = View!.Find(name);
                        if (element is not null && field.FieldType.IsInstanceOfType(element))
                            field.SetValue(component, element);
                        else
                            Debug.LogError($"[UI] {Actor.Name}: {type.Name}.{field.Name} needs a {field.FieldType.Name} named \"{name}\"{(element is null ? string.Empty : $", but that is a {element.Type}")}");
                    }
                }
                try
                {
                    ready?.Invoke(component, null);
                }
                catch (TargetInvocationException e)
                {
                    Debug.LogException(e.InnerException ?? e);
                }
            }
        }

        private void Drop()
        {
            if (View is not { } view)
                return;
            View = null;
            view.Dispose();
            if (!view.IsPreview)
                Closed?.Invoke();
        }
    }
}
