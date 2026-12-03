// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using xg;
using xg.editor;
using xg.imui;

namespace xgEditor.CoreCLR
{
    // The [InspectorButton] methods of a component, drawn as a row of buttons under its fields. The attribute is matched
    // by name, so components from any load context (the game project's included) get their buttons, and the method is
    // invoked on the live component through its own MethodInfo.
    internal static class InspectorButtons
    {
        private const float Spacing = 4.0f;
        private const int HookDelayDraws = 60;

        private sealed record Button(MethodInfo Method, string Label, string? Tooltip);

        private static readonly Dictionary<Type, Button[]> _byType = new();
        private static readonly string? _hookLabel = Environment.GetEnvironmentVariable("XG_UI_TEST_INSPECT_BUTTON");
        private static int _hookDraws;

        public static bool Has(Type type) => ButtonsOf(type).Length > 0;

        public static void Draw(ActorID actor, object component, bool readOnly)
        {
            Button[] buttons = ButtonsOf(component.GetType());
            if (buttons.Length == 0)
                return;
            Gui.Space(2.0f);
            float available = Gui.AvailableSize.x;
            float used = 0.0f;
            for (int i = 0; i < buttons.Length; i++)
            {
                Button button = buttons[i];
                float width = Gui.MeasureText(button.Label).x + 16.0f;
                if (i > 0 && used + Spacing + width <= available)
                {
                    Gui.SameLine(Spacing);
                    used += Spacing + width;
                }
                else
                {
                    used = width;
                }
                bool clicked;
                using (Gui.Id(5000 + i))
                using (Gui.Disabled(readOnly))
                    clicked = Gui.Button(button.Label);
                if (button.Tooltip is { Length: > 0 } tooltip)
                    Gui.Tooltip(tooltip);
                if (!readOnly && (clicked || IsHooked(button)))
                    Invoke(actor, component, button);
            }
        }

        public static void Clear() => _byType.Clear();

        private static bool IsHooked(Button button)
        {
            if (_hookLabel is null || _hookDraws < 0 || !string.Equals(_hookLabel, button.Label, StringComparison.OrdinalIgnoreCase))
                return false;
            if (++_hookDraws < HookDelayDraws)
                return false;
            _hookDraws = -1;
            return true;
        }

        private static void Invoke(ActorID actor, object component, Button button)
        {
            try
            {
                button.Method.Invoke(component, null);
                Debug.Log($"[Debug] Inspector invoked {component.GetType().Name}.{button.Method.Name} on {ActorTree.GetName(actor)}");
            }
            catch (TargetInvocationException e) when (e.InnerException is not null)
            {
                Debug.LogException(e.InnerException);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
        }

        private static Button[] ButtonsOf(Type type)
        {
            if (_byType.TryGetValue(type, out Button[]? cached))
                return cached;
            List<Button> found = new();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            List<Type> chain = new();
            for (Type? current = type; current is not null && current != typeof(object); current = current.BaseType)
                chain.Insert(0, current);
            foreach (Type declaring in chain)
            {
                foreach (MethodInfo method in declaring.GetMethods(flags | BindingFlags.DeclaredOnly))
                {
                    if (method.GetParameters().Length != 0 || method.ContainsGenericParameters)
                        continue;
                    CustomAttributeData? data = TypeBridge.GetAttributeData(method, typeof(InspectorButtonAttribute));
                    if (data is null)
                        continue;
                    string? label = data.ConstructorArguments.Count > 0 ? data.ConstructorArguments[0].Value as string : null;
                    string? tooltip = null;
                    foreach (CustomAttributeNamedArgument argument in data.NamedArguments)
                        if (argument.MemberName == nameof(InspectorButtonAttribute.Tooltip))
                            tooltip = argument.TypedValue.Value as string;
                    found.Add(new Button(method, string.IsNullOrEmpty(label) ? SerializedProperty.Nicify(method.Name) : label, tooltip));
                }
            }
            Button[] buttons = found.ToArray();
            _byType[type] = buttons;
            return buttons;
        }
    }
}
