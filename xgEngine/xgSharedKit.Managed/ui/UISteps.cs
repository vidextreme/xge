// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.math;

namespace xg.ui
{
    // What the Steps of a UI share. They act on a slot with a UI Document; in a document's own graph that is Self.
    public abstract class UIStep : Step<UIDocument>
    {
        // Seconds a repeating motion takes to come to rest when it is stopped.
        protected const float RestSeconds = 0.15f;

        private protected UIElement? FindElement(SlotRef<UIDocument> slot, UIElementRef element)
        {
            if (slot.Object.View is not { } view)
            {
                Debug.LogError($"[UI] {slot.Actor?.Name}: its UI Document isn't open");
                return null;
            }
            UIElement? found = UISteps.Find(Context.Play, slot.Object, element);
            if (found is null)
                Debug.LogError(element.IsNone ? $"[UI] {Context.Play.Graph.Name}: a UI Step has no element" : $"[UI] {Context.Play.Graph.Name}: {(view.Data.Root.Name.Length > 0 ? slot.Actor?.Name : "The document")} has no element {element.Id}");
            return found;
        }
    }

    public static class UISteps
    {
        internal static UIElement? Find(ChoreoPlay play, UIDocument document, UIElementRef? element)
        {
            if (element is null || element.IsNone || document.View is not { } view)
                return null;
            UIScope scope = ReferenceEquals(play.Self, document.Actor) && play.Host is UIScope ? document.ScopeOf(play) ?? view.Scope : view.Scope;
            return scope.Elements.GetValueOrDefault(element.Id) ?? scope.Find(element.Id);
        }

        [Condition("Is Visible", Category = "UI", Tooltip = "Whether an element and everything around it is shown")]
        public static bool IsVisible(StepContext context, SlotRef<UIDocument> document, UIElementRef element) =>
            document.Object is { } from && Find(context.Play, from, element) is { } found && found.Info.IsShown;

        [Condition("Is On", Category = "UI", Tooltip = "Whether a Toggle is on, or a Slider or Progress is above its minimum")]
        public static bool IsOn(StepContext context, SlotRef<UIDocument> document, UIElementRef element) =>
            document.Object is { } from && Find(context.Play, from, element) is { } found && found.GetNumber(UIProperty.Value) > found.GetNumber(UIProperty.Minimum);
    }

    [Step("Animate", Category = "UI", Preview = true, Icon = "Effects", Tooltip = "Moves properties of an element: slide, fade, grow, change colour")]
    public sealed class AnimateStep : UIStep
    {
        [Tooltip("The element that moves")]
        public UIElementRef Element = new();
        [Tooltip("What changes. Without From it starts at what is shown, without To it ends at the element's own value")]
        public UIMoves Properties = UIMoves.Of((UIProperty.Opacity, 0, null));
        [Tooltip("How long it takes")]
        public float Seconds = 0.3f;
        [Tooltip("Waits this long before it starts, already showing From")]
        public float Delay;
        public EaseType Ease = EaseType.OutCubic;
        [Tooltip("Goes back and forth until it is stopped, for example by Lives With")]
        public bool Repeat;

        private readonly UIMotion _motion = new();
        private float _restFrom;
        private bool _resting;

        protected override void OnStart(SlotRef<UIDocument> slot)
        {
            _resting = false;
            if (FindElement(slot, Element) is not { } element)
            {
                Fail();
                return;
            }
            if (_motion.Start(element, Properties) is { } error)
            {
                Debug.LogError($"[UI] {Context.Play.Graph.Name}: Animate {element}: {error}");
                Fail();
                return;
            }
            if (UI.ReduceMotion && Repeat)
                _motion.Cancel();
            else
                Advance();
        }

        protected override void OnUpdate(float deltaTime) => Advance();

        private void Advance()
        {
            if (_resting)
            {
                float back = (ElapsedTime - _restFrom) / RestSeconds;
                _motion.Show(EaseType.OutCubic.At(back));
                if (back < 1.0f)
                    return;
                _motion.Finish();
                End();
                return;
            }
            if (UI.ReduceMotion && Repeat)
                return;
            if (_motion.IsOver)
            {
                End();
                return;
            }
            float at = ElapsedTime - MathF.Max(Delay, 0.0f), seconds = UI.ReduceMotion ? 0.0f : MathF.Max(Seconds, 0.0f);
            if (Repeat && seconds > 0.0f)
            {
                float phase = MathF.Max(at, 0.0f) / seconds % 2.0f;
                _motion.Show(Ease.At(phase > 1.0f ? 2.0f - phase : phase));
            }
            else if (at < seconds)
                _motion.Show(Ease.At(at / seconds));
            else
            {
                _motion.Finish();
                End(at - seconds);
            }
        }

        protected override void OnTryEnd()
        {
            if (!Repeat || UI.ReduceMotion || _motion.IsOver)
            {
                _motion.Finish();
                End();
                return;
            }
            _resting = true;
            _restFrom = ElapsedTime;
            _motion.TurnToRest();
        }

        protected override void OnEnd(StepEnd end)
        {
            if (end == StepEnd.Stopped)
                _motion.Cancel();
        }
    }

    [Step("Stagger Children", Category = "UI", Preview = true, Icon = "UIColumn", Tooltip = "Animates each child of a container, one after the other")]
    public sealed class StaggerStep : UIStep
    {
        [Tooltip("The container whose children move")]
        public UIElementRef Container = new();
        [Tooltip("What changes. Without From it starts at what is shown, without To it ends at the element's own value")]
        public UIMoves Properties = UIMoves.Of((UIProperty.Opacity, 0, null), (UIProperty.OffsetY, 20, null));
        [Tooltip("How long each child takes")]
        public float Seconds = 0.25f;
        [Tooltip("Seconds from one child to the next")]
        public float Between = 0.05f;
        public EaseType Ease = EaseType.OutCubic;
        [Tooltip("The last child goes first")]
        public bool Reverse;

        private readonly List<UIMotion> _motions = new();

        protected override void OnStart(SlotRef<UIDocument> slot)
        {
            _motions.Clear();
            if (FindElement(slot, Container) is not { } container)
            {
                Fail();
                return;
            }
            foreach (UIElement child in container.Children)
            {
                if (!child.Visible)
                    continue;
                UIMotion motion = new();
                if (motion.Start(child, Properties) is { } error)
                {
                    Debug.LogError($"[UI] {Context.Play.Graph.Name}: Stagger Children, {child}: {error}");
                    Fail();
                    return;
                }
                _motions.Add(motion);
            }
            if (Reverse)
                _motions.Reverse();
            Advance();
        }

        protected override void OnUpdate(float deltaTime) => Advance();

        private void Advance()
        {
            float seconds = UI.ReduceMotion ? 0.0f : MathF.Max(Seconds, 0.0f), between = UI.ReduceMotion ? 0.0f : MathF.Max(Between, 0.0f);
            for (int i = 0; i < _motions.Count; i++)
            {
                float at = ElapsedTime - i * between;
                if (at >= seconds)
                    _motions[i].Finish();
                else
                    _motions[i].Show(Ease.At(at / seconds));
            }
            float all = seconds + Math.Max(_motions.Count - 1, 0) * between;
            if (ElapsedTime >= all)
                End(ElapsedTime - all);
        }

        protected override void OnTryEnd()
        {
            foreach (UIMotion motion in _motions)
                motion.Finish();
            End();
        }

        protected override void OnEnd(StepEnd end)
        {
            if (end != StepEnd.Finished)
                foreach (UIMotion motion in _motions)
                    motion.Cancel();
        }
    }

    [Step("Wait for Input", Category = "UI", Preview = true, Icon = "Cursor", OnSlot = true, Tooltip = "Waits until a control is pressed or an element is clicked. With neither: any key or button")]
    public sealed class WaitForInputStep : Step
    {
        [Tooltip("A control of the document's Control Profile, or of another active one")]
        [UIName(UINameKind.Control)]
        public string Control = string.Empty;
        [Tooltip("An element whose click also ends the wait")]
        public UIElementRef Element = new();

        private UIView? _view;
        private UIElement? _element;

        protected override void OnStart(SlotRef slot)
        {
            _element = null;
            if (Element.IsNone)
                return;
            if (slot.Get<UIDocument>() is not { View: { } view } document || UISteps.Find(Context.Play, document, Element) is not { } element)
            {
                Debug.LogError($"[UI] {Context.Play.Graph.Name}: Wait for Input: {slot.Name} shows no element {Element.Id}");
                Fail();
                return;
            }
            _element = element;
            _view = view;
            view.Event += OnEvent;
        }

        protected override void OnUpdate(float deltaTime)
        {
            if (Control.Length > 0 ? ControlSystem.IsPressed(Control) : Element.IsNone && (Input.TopState.AnyPressed || UIRuntime.PreviewPressed) && ElapsedTime > deltaTime)
                End();
            else if (_view is { IsOpen: false })
                Fail();
        }

        private void OnEvent(UIElement element, UIEventType type, object? value)
        {
            if (type == UIEventType.Click && (ReferenceEquals(element, _element) || _element is { IsValid: false } && element.Id == _element.Id))
                End();
        }

        protected override void OnEnd(StepEnd end)
        {
            if (_view is not null)
                _view.Event -= OnEvent;
            _view = null;
        }
    }

    [Step("Open UI", Category = "UI", Preview = true, Icon = "UIDocument", OnSlot = true, Signals = true,
        Tooltip = "Opens a UI Document over this one and waits until it closes. What it was closed with is sent as the signal of that name")]
    public sealed class OpenUIStep : Step
    {
        [Tooltip("The document to open. None = the UI Document of the slot")]
        public UIDocumentRef Document;
        [Tooltip("Off: the flow goes on at once, and the document stays open")]
        public bool WaitUntilClosed = true;

        private UIDocument? _opened;

        protected override void OnStart(SlotRef slot)
        {
            UIDocument? from = slot.Get<UIDocument>();
            if (Document.IsNone)
                _opened = from;
            else
            {
                Actor holder = Actor.Create(UIFiles.LoadDocument(Document.Guid) is null ? "UI" : $"{slot.Actor?.Name} UI");
                _opened = new UIDocument { Document = Document, OpenOnStart = false, OwnsActor = true, Order = (from?.Order ?? 0) + 1, Theme = from?.Theme ?? default,
                    Previews = from?.Previews == true, Target = from?.Target ?? 0, TargetScale = from?.TargetScale ?? 0.0f };
                holder.AddComponent(_opened);
                from?.ShareSlots(_opened);
            }
            if (_opened?.Open() is null)
            {
                Debug.LogError($"[UI] {Context.Play.Graph.Name}: Open UI {(_opened is null ? $"needs a document, or a UI Document in {slot.Name}" : "can't open its document")}");
                if (_opened is { OwnsActor: true, IsAttached: true })
                    _opened.Actor.Destroy(0.0f);
                _opened = null;
                Fail();
                return;
            }
            if (WaitUntilClosed)
                _opened.Closed += OnClosed;
            else
            {
                _opened = null;
                End();
            }
        }

        private void OnClosed()
        {
            string result = _opened?.Result ?? string.Empty;
            Forget();
            if (result.Length > 0)
                Context.Play.SendSignal(Context, result, null);
            End();
        }

        private void Forget()
        {
            if (_opened is not null)
                _opened.Closed -= OnClosed;
            _opened = null;
        }

        protected override void OnTryEnd()
        {
            if (_opened is { IsClosing: false } opened)
                opened.Close();
            else if (_opened is null)
                End();
        }

        protected override void OnEnd(StepEnd end)
        {
            UIDocument? left = _opened;
            Forget();
            if (left is { IsAttached: true })
                left.CloseNow();
        }
    }

    [Step("Close UI", Category = "UI", Preview = true, Icon = "WinClose", Tooltip = "Closes the UI Document, after the flows of its Closing signal")]
    public sealed class CloseUIStep : UIStep
    {
        [Tooltip("What it was closed with, for example Confirmed. An Open UI Step that waits sends it as a signal")]
        public string Result = string.Empty;

        protected override void OnStart(SlotRef<UIDocument> slot)
        {
            UIDocument document = slot.Object;
            if (ReferenceEquals(document.Actor, Self))
                document.Finish(Context.Play, Result);
            else
                document.Close(Result);
            End();
        }
    }

    [Step("Set State", Category = "UI", Preview = true, Icon = "UITheme", Tooltip = "Turns a state of the style's own on or off, such as LowHealth, or Disabled")]
    public sealed class SetStateStep : UIStep
    {
        public UIElementRef Element = new();
        [Tooltip("A state the theme or document names, or Disabled")]
        [UIName(UINameKind.State)]
        public string State = string.Empty;
        public bool On = true;

        protected override void OnStart(SlotRef<UIDocument> slot)
        {
            if (FindElement(slot, Element) is not { } element)
            {
                Fail();
                return;
            }
            if (State.Equals(nameof(UIState.Disabled), StringComparison.OrdinalIgnoreCase))
                element.Enabled = !On;
            else
                try
                {
                    element.SetState(State, On);
                }
                catch (ArgumentException e)
                {
                    Debug.LogError($"[UI] {Context.Play.Graph.Name}: Set State: {e.Message}");
                    Fail();
                    return;
                }
            End();
        }
    }

    [Step("Set Text", Category = "UI", Preview = true, Icon = "UIText", Tooltip = "Shows another text")]
    public sealed class SetTextStep : UIStep
    {
        public UIElementRef Element = new();
        public string Text = string.Empty;

        protected override void OnStart(SlotRef<UIDocument> slot)
        {
            if (FindElement(slot, Element) is not { } element)
            {
                Fail();
                return;
            }
            element.Set(UIProperty.Text, Text);
            End();
        }
    }

    [Step("Set Number", Category = "UI", Preview = true, Icon = "UISlider", Tooltip = "Sets the value of a Progress, Slider or Toggle (1 = on)")]
    public sealed class SetNumberStep : UIStep
    {
        public UIElementRef Element = new();
        public float Value = 1.0f;

        protected override void OnStart(SlotRef<UIDocument> slot)
        {
            if (FindElement(slot, Element) is not { } element)
            {
                Fail();
                return;
            }
            element.Set(UIProperty.Value, Value);
            End();
        }
    }

    [Step("Focus", Category = "UI", Preview = true, Icon = "UIButton", Tooltip = "Gives an element the keyboard and gamepad")]
    public sealed class FocusStep : UIStep
    {
        public UIElementRef Element = new();

        protected override void OnStart(SlotRef<UIDocument> slot)
        {
            if (FindElement(slot, Element) is not { } element)
            {
                Fail();
                return;
            }
            element.Focus();
            End();
        }
    }

    [Step("Show Element", Category = "UI", Preview = true, Icon = "Eye", Tooltip = "Shows a hidden element")]
    public sealed class ShowElementStep : UIStep
    {
        public UIElementRef Element = new();

        protected override void OnStart(SlotRef<UIDocument> slot)
        {
            if (FindElement(slot, Element) is not { } element)
            {
                Fail();
                return;
            }
            element.Visible = true;
            End();
        }
    }

    [Step("Hide Element", Category = "UI", Preview = true, Icon = "EyeOff", Tooltip = "Hides an element. It takes no space and no input")]
    public sealed class HideElementStep : UIStep
    {
        public UIElementRef Element = new();

        protected override void OnStart(SlotRef<UIDocument> slot)
        {
            if (FindElement(slot, Element) is not { } element)
            {
                Fail();
                return;
            }
            element.Visible = false;
            End();
        }
    }

    internal static class UIEase
    {
        public static float At(this EaseType ease, float share) => share <= 0.0f ? 0.0f : share >= 1.0f ? 1.0f : xg.math.Ease.Evaluate(ease, share);
    }
}
