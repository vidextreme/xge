// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text;
using xg.math;

namespace xg.ui
{
    // One element of an open document. It stays the same object when the document is edited while the game runs.
    public unsafe class UIElement : IContextObject
    {
        internal uint Native;
        internal UIScope Scope = null!;

        public UIView View { get; internal set; } = null!;
        public UIElementData Data { get; internal set; } = null!;
        public UIElement? Parent { get; internal set; }
        // The elements in it, in order. A List has the items it shows now.
        public IEnumerable<UIElement> Children => this is ListView list ? list.Items.OrderBy(i => i.Key).Select(i => i.Value.Root)
            : Data.Type == UIElementType.Document ? Scope.InsideOf(this) is { } inside ? new[] { inside.Root } : Array.Empty<UIElement>()
            : Data.Children.Select(c => Scope.Elements.GetValueOrDefault(c.Id)).OfType<UIElement>();
        public string Name => Data.Name;
        public string Id => Data.Id;
        public UIElementType Type => Data.Type;
        // False once its document is closed or it was removed.
        public bool IsValid => Native != 0;

        public event Action<UIElement>? HoverStarted;
        public event Action<UIElement>? HoverEnded;
        public event Action<UIElement>? FocusGained;
        public event Action<UIElement>? FocusLost;

        public bool Visible
        {
            get => GetNumber(UIProperty.Visible) != 0.0f;
            set => Set(UIProperty.Visible, value);
        }

        public bool Enabled
        {
            get => GetNumber(UIProperty.Enabled) != 0.0f;
            set => Set(UIProperty.Enabled, value);
        }

        public float Opacity
        {
            get => GetNumber(UIProperty.Opacity);
            set => Set(UIProperty.Opacity, value);
        }

        public bool IsFocused => IsValid && UI.Status is var status && status.FocusDocument == View.Native && status.FocusElement == Native;
        public bool IsHovered => IsValid && UI.Status is var status && status.HoverDocument == View.Native && status.HoverElement == Native;

        // Sets the element's own value, which stays until it is set again or cleared.
        public void Set(UIProperty property, float value) => Set(property, UIValue.Of(value));
        public void Set(UIProperty property, bool value) => Set(property, UIValue.Of(value));
        public void Set(UIProperty property, string text) => Set(property, UIValue.Of(text));
        public void Set(UIProperty property, Color color) => Set(property, UIValue.Of(color.r, color.g, color.b, color.a));
        public void Set<T>(UIProperty property, T choice) where T : unmanaged, Enum => Set(property, (float)Convert.ToInt32(choice));

        public void Set(UIProperty property, UIValue value) => Set(UIState.Normal, property, value);

        internal void Set(UIState state, UIProperty property, UIValue value)
        {
            if (!IsValid)
                return;
            if (UICatalog.Get(property).IsText)
                UINative.XG_UISetText(UINative.Engine, UINative.Module, View.Native, Native, state, property, value.Text ?? string.Empty);
            else
                UINative.XG_UISetValue(UINative.Engine, UINative.Module, View.Native, Native, state, property, &value.X);
        }

        // Goes back to what the document, the style or the default says.
        public void Clear(UIProperty property)
        {
            if (!IsValid)
                return;
            UINative.XG_UIClearValue(UINative.Engine, UINative.Module, View.Native, Native, UIState.Normal, property);
            Scope.ApplyValue(this, property);
        }

        // As it is shown now, with its style, state and animations.
        public UIValue Get(UIProperty property)
        {
            UIValue value = default;
            if (!IsValid)
                return value;
            if (UICatalog.Get(property).IsText)
                value.Text = GetText(property);
            else
                UINative.XG_UIGetValue(UINative.Engine, UINative.Module, View.Native, Native, property, &value.X);
            return value;
        }

        public float GetNumber(UIProperty property) => Get(property).X;

        public string GetText(UIProperty property)
        {
            if (!IsValid)
                return string.Empty;
            Span<byte> small = stackalloc byte[256];
            fixed (byte* text = small)
            {
                uint length = UINative.XG_UIGetText(UINative.Engine, UINative.Module, View.Native, Native, property, text, (uint)small.Length);
                if (length < small.Length)
                    return Encoding.UTF8.GetString(text, (int)length);
                byte[] large = new byte[length + 1];
                fixed (byte* all = large)
                    length = Math.Min(length, UINative.XG_UIGetText(UINative.Engine, UINative.Module, View.Native, Native, property, all, (uint)large.Length));
                return Encoding.UTF8.GetString(large, 0, (int)length);
            }
        }

        // Turns a state of the style's or document's own on or off, such as "LowHealth".
        public void SetState(string name, bool on = true)
        {
            if (!View.Theme.TryState(name, out UIState state) || state < UIState.Custom0 || state > UIState.Custom7)
                throw new ArgumentException($"\"{name}\" can't be turned on: it isn't a state of its own, or there are more than {UITheme.MaximumStates}", nameof(name));
            if (IsValid)
                UINative.XG_UISetCustomState(UINative.Engine, UINative.Module, View.Native, Native, state, on ? 1 : 0);
        }

        // Moves a value from what it is now. hold keeps the last value until StopAnimation or Set; else the element goes back.
        public Operation Animate(UIProperty property, float to, float seconds, EaseType ease = EaseType.OutCubic, float delay = 0.0f, bool hold = true) =>
            Animate(property, UIValue.Of(to), seconds, ease, delay, hold);

        public Operation Animate(UIProperty property, Color to, float seconds, EaseType ease = EaseType.OutCubic, float delay = 0.0f, bool hold = true) =>
            Animate(property, UIValue.Of(to.r, to.g, to.b, to.a), seconds, ease, delay, hold);

        private Operation Animate(UIProperty property, UIValue to, float seconds, EaseType ease, float delay, bool hold)
        {
            if (!UICatalog.Get(property).Has(UIPropertyFlags.Animatable))
                throw new ArgumentException($"{property} can't be animated", nameof(property));
            Operation operation = View.StartAnimation(this, property);
            if (IsValid)
                UINative.XG_UIAnimate(UINative.Engine, UINative.Module, View.Native, Native, property, &to.X, seconds, delay, (int)ease, hold ? 1 : 0);
            else
                operation.Finish(OperationStatus.Canceled, null);
            return operation;
        }

        // What it is without animations.
        internal UIValue GetRest(UIProperty property)
        {
            UIValue value = default;
            if (IsValid)
                UINative.XG_UIGetRestValue(UINative.Engine, UINative.Module, View.Native, Native, property, &value.X);
            return value;
        }

        // Shows a value until another animation, StopAnimation or Set takes over.
        internal void Show(UIProperty property, UIValue value)
        {
            if (IsValid)
                UINative.XG_UIShowValue(UINative.Engine, UINative.Module, View.Native, Native, property, &value.X);
        }

        public void StopAnimation(UIProperty property)
        {
            if (!IsValid)
                return;
            UINative.XG_UIStopAnimation(UINative.Engine, UINative.Module, View.Native, Native, property);
            View.EndAnimation(this, property, OperationStatus.Canceled);
        }

        public void Focus()
        {
            if (IsValid)
                UINative.XG_UISetFocus(UINative.Engine, UINative.Module, View.Native, Native);
        }

        public UIElementInfo Info
        {
            get
            {
                UIElementInfo info = new() { Size = (uint)sizeof(UIElementInfo) };
                if (IsValid)
                    UINative.XG_UIGetElementInfo(UINative.Engine, UINative.Module, View.Native, Native, &info);
                return info;
            }
        }

        internal virtual object? OnEvent(UIEventType type, float value)
        {
            switch (type)
            {
                case UIEventType.HoverStart: HoverStarted?.Invoke(this); break;
                case UIEventType.HoverEnd: HoverEnded?.Invoke(this); break;
                case UIEventType.FocusStart: FocusGained?.Invoke(this); break;
                case UIEventType.FocusEnd: FocusLost?.Invoke(this); break;
            }
            return null;
        }

        public override string ToString() => $"{Data.Title} ({Type})";

        internal static UIElement Make(UIElementType type) => type switch
        {
            UIElementType.Text => new Label(),
            UIElementType.Image => new Image(),
            UIElementType.Button => new Button(),
            UIElementType.Progress => new ProgressBar(),
            UIElementType.Slider => new Slider(),
            UIElementType.Toggle => new Toggle(),
            UIElementType.Input => new InputField(),
            UIElementType.Scroll => new ScrollView(),
            UIElementType.List => new ListView(),
            _ => new UIElement(),
        };
    }

    public sealed class Label : UIElement
    {
        public string Text { get => GetText(UIProperty.Text); set => Set(UIProperty.Text, value); }
        public Color Color { set => Set(UIProperty.Color, value); }
    }

    public sealed class Image : UIElement
    {
        // A texture's GUID.
        public string Texture { get => GetText(UIProperty.Image); set => Set(UIProperty.Image, value); }
    }

    public sealed class Button : UIElement
    {
        public event Action? Clicked;
        public string Text { get => GetText(UIProperty.Text); set => Set(UIProperty.Text, value); }

        internal override object? OnEvent(UIEventType type, float value)
        {
            if (type == UIEventType.Click)
                Clicked?.Invoke();
            return base.OnEvent(type, value);
        }
    }

    public sealed class ProgressBar : UIElement
    {
        public float Value { get => GetNumber(UIProperty.Value); set => Set(UIProperty.Value, value); }
        public float Maximum { get => GetNumber(UIProperty.Maximum); set => Set(UIProperty.Maximum, value); }
    }

    public sealed class Slider : UIElement
    {
        public event Action<float>? Changed;
        public float Value { get => GetNumber(UIProperty.Value); set => Set(UIProperty.Value, value); }

        internal override object? OnEvent(UIEventType type, float value)
        {
            if (type != UIEventType.ValueChanged)
                return base.OnEvent(type, value);
            Changed?.Invoke(value);
            return value;
        }
    }

    public sealed class Toggle : UIElement
    {
        public event Action<bool>? Changed;
        public bool IsOn { get => GetNumber(UIProperty.Value) != 0.0f; set => Set(UIProperty.Value, value); }

        internal override object? OnEvent(UIEventType type, float value)
        {
            if (type != UIEventType.ValueChanged)
                return base.OnEvent(type, value);
            Changed?.Invoke(value != 0.0f);
            return value != 0.0f;
        }
    }

    public sealed class InputField : UIElement
    {
        public event Action<string>? Changed;
        public event Action<string>? Submitted;
        public string Text { get => GetText(UIProperty.Text); set => Set(UIProperty.Text, value); }

        internal override object? OnEvent(UIEventType type, float value)
        {
            if (type is not (UIEventType.TextChanged or UIEventType.Submit))
                return base.OnEvent(type, value);
            string text = Text;
            (type == UIEventType.Submit ? Submitted : Changed)?.Invoke(text);
            return text;
        }
    }

    public class ScrollView : UIElement
    {
        // Moves what is in it, in UI pixels.
        public void ScrollTo(float x, float y)
        {
            if (IsValid)
                UINative.XG_UIScrollTo(UINative.Engine, UINative.Module, View.Native, Native, x, y);
        }
    }

    // Shows its document once per item, only for the items in view.
    public sealed class ListView : ScrollView
    {
        internal readonly Dictionary<int, UIScope> Items = new();
        internal bool FromCode;

        private System.Collections.IList? _items;

        // An item's elements were made, or show another item now.
        public event Action<UIListItem>? ItemShown;

        // The items; the item slot of the list's document reads their members. Changes to the list are noticed.
        public System.Collections.IList? ItemsSource
        {
            get => _items;
            set
            {
                FromCode = true;
                SetItems(value);
            }
        }

        public int Count => _items?.Count ?? 0;

        internal void SetItems(System.Collections.IList? items) => _items = items;
        internal object? ItemAt(int index) => _items is { } items && index < items.Count ? items[index] : null;
        internal void Show(UIScope scope, int index) => ItemShown?.Invoke(new UIListItem(scope, index));

        // Brings an item into view.
        public void ScrollToItem(int index)
        {
            float size = GetNumber(UIProperty.ItemSize) + GetNumber(UIProperty.Gap);
            float at = index / Math.Max(1, (int)GetNumber(UIProperty.Columns)) * size;
            if (GetNumber(UIProperty.Direction) == (float)UIDirection.Horizontal)
                ScrollTo(at, 0.0f);
            else
                ScrollTo(0.0f, at);
        }
    }

    public readonly struct UIListItem
    {
        private readonly UIScope _scope;

        internal UIListItem(UIScope scope, int index)
        {
            _scope = scope;
            Index = index;
        }

        public int Index { get; }
        public UIElement Root => _scope.Root;
        public T? Find<T>(string name) where T : UIElement => _scope.Find(name) as T;
        public T Get<T>(string name) where T : UIElement => Find<T>(name) ?? throw new KeyNotFoundException($"The item has no {typeof(T).Name} \"{name}\"");
    }
}
