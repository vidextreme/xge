// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.Json.Nodes;
using xg.math;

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

    // Shows a UI Document over the Game view, on a surface in the scene or in a render texture.
    [ScriptHosted]
    [ComponentDescription("Shows a UI Document (.xui) over the Game view, in the scene or in a render texture: which theme it uses, what it is on top of, and which actors fill its slots.")]
    [ComponentIcon("UIDocument")]
    public sealed class UIDocument : Component, IDrawGizmos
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

        [Header("Space"), Tooltip("Screen = over the Game view. World = on a flat surface at the actor. Texture = into a render texture that materials can show")]
        public UISpace Space;
        [ShowIf(nameof(Space), UISpace.World), Tooltip("How wide and high it is, in metres, before the actor's scale")]
        public Vector2 Size = new(1.92f, 1.08f);
        [ShowIf(nameof(Space), UISpace.World), Tooltip("How many UI pixels fit in one metre")]
        public float PixelsPerMetre = 1000.0f;
        [ShowIf(nameof(Space), UISpace.World), Tooltip("Turns to the camera")]
        public bool FaceCamera;
        [ShowIf(nameof(Space), UISpace.World), Tooltip("Shows from behind too")]
        public bool DoubleSided;
        [ShowIf(nameof(Space), UISpace.World), Tooltip("Isn't hidden by what is in front of it")]
        public bool AlwaysOnTop;
        [ShowIf(nameof(Space), UISpace.World), Tooltip("Bloom, fog and tone mapping change it. Otherwise its colors are exact")]
        public bool AffectedByPost;
        [ShowIf(nameof(Space), UISpace.Texture), AssetType("rendertexture"), Tooltip("The render texture it is drawn into. A UI Interaction Area on the object that shows it lets the pointer reach it")]
        public AssetReference Texture;
        [ShowIf(nameof(Space), UISpace.World, UISpace.Texture), Tooltip("How far away the pointer reaches it, in metres. 0 = any distance")]
        public float MaxDistance;
        [ShowIf(nameof(Space), UISpace.World, UISpace.Texture), Tooltip("Whether something solid before it stops the pointer")]
        public bool BlockedBySolids = true;
        [ShowIf(nameof(Space), UISpace.World, UISpace.Texture), PhysicsLayers, Tooltip("The physics layers that stop it")]
        public uint BlockingLayers = Physics.AllLayers;

        private readonly Dictionary<string, object?> _set = new();
        private bool _open;
        private bool _started;
        private UIDocumentRef _shown;
        private UIThemeRef _shownTheme;
        private bool _failed;
        private readonly List<ChoreoPlay> _plays = new();
        private int _playsVersion;
        private ControlProfile? _controls;
        private bool _closing;
        private bool _closed;
        private bool _warned;
        private double _closeLimit;
        // A document a Step opened goes with its actor once it closed.
        internal bool OwnsActor;
        // The editor's preview of its graph: drawn into Target instead of the Game view.
        internal bool Previews;
        internal ulong Target;
        internal float TargetScale;

        // The open document, or null while it is closed.
        public UIView? View { get; private set; }
        public bool IsOpen => View is not null && !View.IsPreview;

        // The play of its Choreo Graph while it is open; null without one.
        public ChoreoPlay? Play => _plays.Count > 0 ? _plays[0] : null;
        // What it was closed with ("Confirmed"), empty for nothing.
        public string Result { get; private set; } = string.Empty;
        // Asked to close, while the flows of its Closing signal still play.
        public bool IsClosing => _closing;

        public event Action? Opened;
        public event Action? Closed;

        // Shows it now. The elements are there when this returns.
        public UIView? Open()
        {
            if (_closing)
                CloseNow();
            _started = true;
            _open = true;
            Result = string.Empty;
            Sync(false);
            return View;
        }

        // Closes it, after the flows its graph's Closing signal starts. result is for who opened it.
        public void Close(string result = "")
        {
            if (_closing)
                return;
            _started = true;
            Result = result;
            if (View is not { } view)
            {
                _open = false;
                return;
            }
            _closing = true;
            _closed = Play?.SendGraphSignal(UISignal.Closing, null, () => _closed = true) != true || _closed;
            view.InputOff = true;
            _closeLimit = Time.UnscaledElapsed + ChoreoPlay.OutroLimit;
            if (_closed && !_plays.Exists(p => p.IsBusy))
                CloseNow();
        }

        public void CloseNow()
        {
            _started = true;
            _open = false;
            Drop();
        }

        // Sends a signal to its Choreo Graph.
        public void SendSignal<TSignal>(TSignal signal, IContextObject? about = null) where TSignal : struct, Enum => Play?.SendGraphSignal(signal, about);

        // By name, as its buttons do; false when no Graph Signal node waits for it.
        public bool SendSignal(string signal, IContextObject? about = null) => Play?.SendGraphSignal(signal, about) == true;

        // Once a frame, after the plays: what they asked for that couldn't be done while they ran.
        internal void EndFrame()
        {
            if (!_closing)
                return;
            if (!_closed && Time.UnscaledElapsed > _closeLimit)
            {
                Debug.LogWarning($"[UI] {Actor.Name}: the flow of its Closing signal took longer than {ChoreoPlay.OutroLimit:0} seconds and was cut");
                _closed = true;
            }
            if (_closed)
                CloseNow();
        }

        private void OnSignal(UIScope scope, string signal, UIElement? element)
        {
            if (_closing)
                return;
            foreach (ChoreoPlay play in _plays)
                if (ReferenceEquals(ScopeOf(play), scope))
                {
                    if (!play.SendGraphSignal(signal, element) && !_warned && element is not null)
                    {
                        _warned = true;
                        Debug.LogWarning($"[UI] {element} sends {signal}, but no Graph Signal node of {play.Graph.Name} waits for it");
                    }
                    return;
                }
            if (!_warned && element is not null)
            {
                _warned = true;
                Debug.LogWarning($"[UI] {element} sends {signal}, but its document has no Choreo Graph that runs");
            }
        }

        // Where in the document a play looks for its elements.
        internal UIScope? ScopeOf(ChoreoPlay play) => play.Host is UIScope { Parent: not null } inner ? inner : View?.Scope;

        internal void PumpControls()
        {
            if (_controls is not { } controls || _closing || Play is null)
                return;
            foreach (string control in controls.Controls)
                if (controls.IsPressed(control))
                    SendSignal(control);
        }

        private void StartGraphs()
        {
            if (View is not { } view)
                return;
            _playsVersion = view.Version;
            StartGraph(view.Scope);
            StartInner(view.Scope);
        }

        private void StartInner(UIScope scope)
        {
            foreach (UIScope inner in scope.Nested)
            {
                StartGraph(inner);
                StartInner(inner);
            }
        }

        private void StartGraph(UIScope scope)
        {
            if (!ResourceID.TryParse(scope.Data.Graph, out ResourceID id) || id.File.IsZero || ChoreoGraph.Load(id.File) is not { } graph)
                return;
            if (graph.Problem is { } problem)
            {
                Debug.LogError($"[UI] {Actor.Name}: the Choreo Graph {graph.Name} can't play: {problem}");
                return;
            }
            ChoreoPlay play = ChoreoSystem.Create(graph, Actor, null, Previews, null);
            play.Host = scope;
            play.KeepsPlaying = true;
            foreach (ChoreoEntry entry in graph.Data.Blackboard)
                play.Blackboard.Add(entry, null);
            foreach (ChoreoGraph.Slot slot in graph.Slots)
                if (!slot.Data.IsSelf && scope.SlotValue(slot.Data.Name) is { } value && (value as Actor ?? (value as Component)?.Actor ?? ActorRegistry.GetOwner(value)) is { IsValid: true } actor)
                    play.Fill(slot.Index, actor, false);
            _plays.Add(play);
            ChoreoSystem.Begin(play);
        }

        private void StopGraphs(bool innerOnly)
        {
            foreach (ChoreoPlay play in _plays.ToArray())
                if (!innerOnly || play.Host is UIScope { Parent: not null })
                {
                    _plays.Remove(play);
                    play.StopNow();
                }
        }

        // Its elements were made again: the graphs of the documents in it start anew.
        private void SyncGraphs()
        {
            if (View is not { } view || view.IsPreview && !Previews || _playsVersion == view.Version)
                return;
            _playsVersion = view.Version;
            StopGraphs(true);
            StartInner(view.Scope);
        }

        // Close UI in the graph of a document inside this one tells that Document element.
        internal void Finish(ChoreoPlay play, string result)
        {
            if (play.Host is UIScope { Owner: { } owner })
                View?.Raise(owner, UIView.Finished, result);
            else
                Close(result);
        }

        // Another document opened from this one reads the same actors.
        internal void ShareSlots(UIDocument with)
        {
            if (View is not { } view)
                return;
            foreach (UISlotData slot in view.Data.Slots)
                if (!slot.IsSelf && !slot.IsItem && view.Scope.SlotValue(slot.Name) is { } value)
                    with._set[slot.Name] = value;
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
            edit &= !Previews;
            if (!_started && !edit)
            {
                _started = true;
                _open = OpenOnStart;
            }
            if (!_shown.Equals(Document))
                _failed = false;
            bool wanted = (edit ? OpenOnStart : _open) && Actor.ActiveInHierarchy && !Document.IsNone && !_failed;
            if (View is { } view && (!wanted || view.IsPreview != (edit || Previews) || !_shown.Equals(Document) || !_shownTheme.Equals(Theme)))
                Drop();
            if (!wanted)
                return;
            if (View is null)
                Make(edit);
            else if (Shaped(View.Options) is var options && !Same(options, View.Options))
                View.Options = options;
            SyncGraphs();
            if (edit && View is not null)
                foreach (string name in Slots.Actors.Keys)
                    Fill(name);
        }

        private UIViewOptions Shaped(UIViewOptions options) => options with
        {
            Order = Order,
            Space = Previews ? UISpace.Screen : Space,
            FaceCamera = FaceCamera,
            DoubleSided = DoubleSided,
            AlwaysOnTop = AlwaysOnTop,
            AffectedByPost = AffectedByPost,
        };

        private static bool Same(in UIViewOptions a, in UIViewOptions b) => a.Order == b.Order && a.Space == b.Space && a.FaceCamera == b.FaceCamera
            && a.DoubleSided == b.DoubleSided && a.AlwaysOnTop == b.AlwaysOnTop && a.AffectedByPost == b.AffectedByPost;

        internal void PlaceView()
        {
            if (View is not { } view || view.Options.Space == UISpace.Screen)
                return;
            view.Place(new UISurface
            {
                ToWorld = Space == UISpace.World && Actor.Transform is { } place ? place.LocalToWorld : Matrix4x4.Identity(),
                Size = Size,
                PixelsPerMetre = PixelsPerMetre,
                Texture = Texture,
                MaxDistance = MaxDistance,
                BlockedBy = BlockedBySolids ? BlockingLayers : 0,
                Actor = Actor.ID,
            });
        }

        public void OnDrawGizmos(in GizmoContext context)
        {
            if (Space == UISpace.World && context.IsSelected && Actor.Transform is { } place)
                UIGizmos.Rectangle(place.LocalToWorld, Size);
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
            View = UIView.Create(data, theme, Shaped(new UIViewOptions { Preview = edit || Previews, Target = Target, Scale = TargetScale }), Actor, Document.Guid.ToString());
            PlaceView();
            foreach (string name in Slots.Actors.Keys)
                Fill(name);
            foreach ((string name, object? value) in _set)
                View.SetSlot(name, value);
            View.CloseRequested += () => Close();
            View.Signaled += OnSignal;
            View.BackPressed += () =>
            {
                if (_controls?.Controls.Contains(UISignal.Back) != true)
                    SendSignal(UISignal.Back);
            };
            View.Refresh();
            if (edit)
                return;
            if (Previews)
            {
                StartGraphs();
                return;
            }
            foreach (UISlotData slot in data.Slots)
                if (slot.Required && !slot.IsItem && !slot.IsSelf && !_set.ContainsKey(slot.Name) && Slots.Actors.GetValueOrDefault(slot.Name)?.IsSet != true)
                    Debug.LogWarning($"[UI] {Actor.Name}: nothing fills the slot {slot.Name} of its UI Document");
            if (ResourceID.TryParse(data.Controls, out ResourceID controls) && !controls.File.IsZero)
            {
                _controls = ControlProfile.Open(controls.File);
                if (_controls is not null)
                    _controls.OfTop = data.Modal;
                _controls?.Push(data.Modal ? ControlMode.Exclusive : ControlMode.Shared);
            }
            NotifyReady();
            StartGraphs();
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
            StopGraphs(false);
            _controls?.Pop();
            _controls = null;
            View = null;
            _closing = false;
            _closed = false;
            view.Dispose();
            if (!view.IsPreview || Previews)
                Closed?.Invoke();
            if (OwnsActor && IsAttached && (!view.IsPreview || Previews))
                Actor.Destroy(0.0f);
        }
    }
}
