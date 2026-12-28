// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "UIDocument.h"
#include <yoga/Yoga.h>
#include "xgEasing.h"

namespace xg::ui
{
    namespace
    {
        // The order a later state wins in, which is the order of UIState.
        template <typename Visit>
        void EachState(uint32_t states, const Visit& visit)
        {
            for (uint32_t i = 1; i < StateCount; ++i)
                if ((states & (1u << i)) != 0)
                    visit(static_cast<UIState>(i));
        }

        void Put(const ValueSet& from, UIState state, Look& look, std::string* texts)
        {
            for (const ValueSet::Number& number : from.Numbers)
                if (number.State == state)
                    look.Set(number.Property, number.Value);
            for (const ValueSet::String& string : from.Strings)
                if (string.State == state)
                    texts[TextSlotOf(string.Property)] = string.Value;
        }
    }

    uint32_t ColorSlotOf(UIProperty property)
    {
        switch (property)
        {
        case UIProperty::Fill: return 0;
        case UIProperty::Color: return 1;
        case UIProperty::Outline: return 2;
        case UIProperty::FillEnd: return 3;
        case UIProperty::Shadow: return 4;
        case UIProperty::TextOutline: return 5;
        case UIProperty::TextShadow: return 6;
        default: return UINoIndex;
        }
    }

    uint32_t TextSlotOf(UIProperty property)
    {
        switch (property)
        {
        case UIProperty::Text: return static_cast<uint32_t>(TextSlot::Text);
        case UIProperty::TextKey: return static_cast<uint32_t>(TextSlot::TextKey);
        case UIProperty::Placeholder: return static_cast<uint32_t>(TextSlot::Placeholder);
        case UIProperty::Font: return static_cast<uint32_t>(TextSlot::Font);
        case UIProperty::Image: return static_cast<uint32_t>(TextSlot::Image);
        case UIProperty::Control: return static_cast<uint32_t>(TextSlot::Control);
        case UIProperty::Mask: return static_cast<uint32_t>(TextSlot::Mask);
        default: return UINoIndex;
        }
    }

    void Look::Get(UIProperty property, float* value) const
    {
        const uint32_t color = ColorSlotOf(property);
        if (color != UINoIndex)
        {
            std::memcpy(value, Colors[color], sizeof(Colors[color]));
            return;
        }
        value[0] = Numbers[static_cast<uint32_t>(property)];
        value[1] = value[2] = value[3] = 0.0f;
    }

    void Look::Set(UIProperty property, const float* value)
    {
        const uint32_t color = ColorSlotOf(property);
        if (color != UINoIndex)
            std::memcpy(Colors[color], value, sizeof(Colors[color]));
        else
            Numbers[static_cast<uint32_t>(property)] = value[0];
    }

    bool Look::Same(const Look& other, UIProperty property) const
    {
        const uint32_t color = ColorSlotOf(property);
        if (color != UINoIndex)
            return std::equal(Colors[color], Colors[color] + 4, other.Colors[color]);
        return Numbers[static_cast<uint32_t>(property)] == other.Numbers[static_cast<uint32_t>(property)];
    }

    bool ValueSet::Set(UIState state, UIProperty property, const float* value)
    {
        const bool color = ColorSlotOf(property) != UINoIndex;
        const float four[4] = { value[0], color ? value[1] : 0.0f, color ? value[2] : 0.0f, color ? value[3] : 0.0f };
        for (Number& number : Numbers)
        {
            if (number.State != state || number.Property != property)
                continue;
            if (std::equal(four, four + 4, number.Value))
                return false;
            std::memcpy(number.Value, four, sizeof(four));
            return true;
        }
        Number added = { state, property, {} };
        std::memcpy(added.Value, four, sizeof(four));
        Numbers.push_back(added);
        return true;
    }

    bool ValueSet::Set(UIState state, UIProperty property, const char* value)
    {
        const char* text = value ? value : "";
        for (String& string : Strings)
        {
            if (string.State != state || string.Property != property)
                continue;
            if (string.Value == text)
                return false;
            string.Value = text;
            return true;
        }
        Strings.push_back({ state, property, text });
        return true;
    }

    bool ValueSet::Clear(UIState state, UIProperty property)
    {
        const size_t before = Numbers.size() + Strings.size();
        std::erase_if(Numbers, [&](const Number& number) { return number.State == state && number.Property == property; });
        std::erase_if(Strings, [&](const String& string) { return string.State == state && string.Property == property; });
        return Numbers.size() + Strings.size() != before;
    }

    const ValueSet::Number* ValueSet::Find(UIState state, UIProperty property) const
    {
        for (const Number& number : Numbers)
            if (number.State == state && number.Property == property)
                return &number;
        return nullptr;
    }

    void Document::Compute(const Element& element, uint32_t states, Look& look, std::string* texts) const
    {
        for (uint32_t i = 0; i < PropertyCount; ++i)
        {
            float value[4];
            GetUIPropertyDefault(element.Type, static_cast<UIProperty>(i), value);
            look.Set(static_cast<UIProperty>(i), value);
        }
        const Style* style = element.Style ? _host.FindStyle(element.Style) : nullptr;
        if (style)
            Put(style->Values, UIState::Normal, look, texts);
        Put(element.Own, UIState::Normal, look, texts);
        if (style)
            EachState(states, [&](UIState state) { Put(style->Values, state, look, texts); });
        EachState(states, [&](UIState state) { Put(element.Own, state, look, texts); });
    }

    void Document::Changed(UIProperty property)
    {
        _draw = true;
        if (ui::Has(GetUIPropertyInfo(static_cast<uint32_t>(property))->Flags, UIPropertyFlags::Layout))
            _layout = true;
    }

    void Document::RemoveTween(Element& element, UIProperty property, bool fromCode)
    {
        std::erase_if(element.Tweens, [&](const Tween& tween) { return tween.Property == property && tween.FromCode == fromCode; });
    }

    void Document::Apply(Element& element, uint32_t states)
    {
        const bool stateChanged = !element.First && states != element.States;
        Look next;
        std::string texts[static_cast<uint32_t>(TextSlot::Count)];
        Compute(element, states, next, texts);

        Transition transition;
        const Style* style = element.Style ? _host.FindStyle(element.Style) : nullptr;
        if (stateChanged && style && !_host.ReduceMotion())
        {
            UIState top = UIState::Normal;
            EachState(states, [&](UIState state) { top = state; });
            transition = style->Transitions[static_cast<uint32_t>(top)];
        }

        for (uint32_t i = 0; i < PropertyCount; ++i)
        {
            const UIProperty property = static_cast<UIProperty>(i);
            if (!element.First && next.Same(element.Target, property))
                continue;
            float value[4];
            next.Get(property, value);
            const UIPropertyInfo* info = GetUIPropertyInfo(i);
            const bool coded = std::any_of(element.Tweens.begin(), element.Tweens.end(),
                [&](const Tween& tween) { return tween.Property == property && tween.FromCode; });
            RemoveTween(element, property, false);
            element.Target.Set(property, value);
            if (coded)
                continue;
            if (transition.Seconds > 0.0f && ui::Has(info->Flags, UIPropertyFlags::Animatable))
            {
                Tween tween = { property, false, false, false, {}, {}, -transition.Delay, transition.Seconds, transition.Ease };
                element.Shown.Get(property, tween.From);
                std::memcpy(tween.To, value, sizeof(value));
                element.Tweens.push_back(tween);
                ++_moving;
                _draw = true;
                continue;
            }
            element.Shown.Set(property, value);
            Changed(property);
        }
        for (uint32_t i = 0; i < static_cast<uint32_t>(TextSlot::Count); ++i)
        {
            if (texts[i] == element.Texts[i])
                continue;
            element.Texts[i] = std::move(texts[i]);
            _layout = true;
            _draw = true;
        }
        element.States = states;
        element.First = false;
        element.Dirty = false;
    }

    void Document::Resolve(Element& element, bool enabled)
    {
        const ValueSet::Number* own = element.Own.Find(UIState::Normal, UIProperty::Enabled);
        enabled = enabled && (!own || own->Value[0] > 0.5f);
        uint32_t states = element.Custom;
        if (element.Forced != UIState::Normal)
            states |= StateBit(element.Forced);
        if (!enabled)
            states |= StateBit(UIState::Disabled);
        else
        {
            if (element.Id == _hover)
                states |= StateBit(UIState::Hover);
            if (element.Id == _pressed && element.Id == _hover)
                states |= StateBit(UIState::Pressed);
            if (element.Id == _focus && (_focusVisible || element.Type == UIElementType::Input))
                states |= StateBit(UIState::Focus);
        }
        if (element.Type == UIElementType::Toggle)
        {
            const ValueSet::Number* value = element.Own.Find(UIState::Normal, UIProperty::Value);
            if (value && value->Value[0] > 0.5f)
                states |= StateBit(UIState::Checked);
        }
        if (element.Dirty || element.First || states != element.States)
            Apply(element, states);
        for (Element* child : element.Children)
            Resolve(*child, enabled);
    }

    void Document::Animate(Element& element, UIProperty property, const float* to, float seconds, float delay, int32_t ease, bool hold)
    {
        const UIPropertyInfo* info = GetUIPropertyInfo(static_cast<uint32_t>(property));
        if (!info || !ui::Has(info->Flags, UIPropertyFlags::Animatable))
            return;
        if (element.First)
        {
            _values = true;
            Refresh();
        }
        RemoveTween(element, property, true);
        RemoveTween(element, property, false);
        if (_host.ReduceMotion())
        {
            seconds = 0.0f;
            delay = 0.0f;
        }
        Tween tween = { property, true, hold, false, {}, {}, -(std::max)(delay, 0.0f), (std::max)(seconds, 0.0f), ease };
        element.Shown.Get(property, tween.From);
        const bool color = ColorSlotOf(property) != UINoIndex;
        for (int i = 0; i < 4; ++i)
            tween.To[i] = i == 0 || color ? to[i] : 0.0f;
        element.Tweens.push_back(tween);
        ++_moving;
        _draw = true;
    }

    void Document::ShowValue(Element& element, UIProperty property, const float* value)
    {
        const UIPropertyInfo* info = GetUIPropertyInfo(static_cast<uint32_t>(property));
        if (!info || !ui::Has(info->Flags, UIPropertyFlags::Animatable))
            return;
        if (element.First)
        {
            _values = true;
            Refresh();
        }
        const auto shown = std::find_if(element.Tweens.begin(), element.Tweens.end(),
            [&](const Tween& tween) { return tween.Property == property && tween.FromCode && tween.Done; });
        if (shown == element.Tweens.end())
        {
            RemoveTween(element, property, true);
            RemoveTween(element, property, false);
            element.Tweens.push_back({ property, true, true, true, {}, {}, 0.0f, 0.0f, 0 });
        }
        float before[4];
        element.Shown.Get(property, before);
        const uint32_t count = ColorSlotOf(property) != UINoIndex ? 4u : 1u;
        if (std::equal(value, value + count, before))
            return;
        element.Shown.Set(property, value);
        Changed(property);
    }

    void Document::StopAnimation(Element& element, UIProperty property)
    {
        RemoveTween(element, property, true);
        float value[4];
        element.Target.Get(property, value);
        element.Shown.Set(property, value);
        Changed(property);
    }

    void Document::AdvanceElement(Element& element, float dt)
    {
        if (!element.Tweens.empty())
        {
            std::vector<UIProperty> ended;
            for (Tween& tween : element.Tweens)
            {
                if (tween.Done)
                    continue;
                tween.Time += dt;
                if (tween.Time < 0.0f)
                {
                    ++_moving;
                    continue;
                }
                const float t = tween.Seconds > 0.0f ? (std::min)(tween.Time / tween.Seconds, 1.0f) : 1.0f;
                const float eased = t >= 1.0f ? 1.0f : Ease(static_cast<EaseType>((std::clamp)(tween.Ease, 0, static_cast<int32_t>(EaseType::Count) - 1)), t);
                float value[4];
                for (int i = 0; i < 4; ++i)
                    value[i] = tween.From[i] + (tween.To[i] - tween.From[i]) * eased;
                element.Shown.Set(tween.Property, value);
                Changed(tween.Property);
                if (t < 1.0f)
                {
                    ++_moving;
                    continue;
                }
                tween.Done = true;
                if (tween.FromCode)
                {
                    ended.push_back(tween.Property);
                    if (!tween.Hold)
                    {
                        element.Target.Get(tween.Property, value);
                        element.Shown.Set(tween.Property, value);
                    }
                }
            }
            std::erase_if(element.Tweens, [](const Tween& tween) { return tween.Done && !tween.Hold; });
            for (UIProperty property : ended)
                Send(UIEventType::AnimationEnd, &element, static_cast<float>(property));
        }
        if (element.ScrollX != element.ScrollToX || element.ScrollY != element.ScrollToY)
        {
            const float share = 1.0f - std::exp(-dt * 18.0f);
            const auto approach = [&](float& at, float to)
            {
                at += (to - at) * share;
                if (std::abs(to - at) < 0.25f || _host.ReduceMotion())
                    at = to;
            };
            approach(element.ScrollX, element.ScrollToX);
            approach(element.ScrollY, element.ScrollToY);
            _draw = true;
            if (element.Type == UIElementType::List)
                _layout = true;
            ++_moving;
        }
        if (element.Type == UIElementType::Input && element.Id == _focus)
        {
            const bool before = std::fmod(element.CaretTime, 1.0f) < 0.5f;
            element.CaretTime += dt;
            if (before != (std::fmod(element.CaretTime, 1.0f) < 0.5f))
                _draw = true;
            ++_moving;
        }
        for (Element* child : element.Children)
            AdvanceElement(*child, dt);
    }

    void Document::Advance(float dt)
    {
        if (_moving == 0 || !_root)
            return;
        _moving = 0;
        AdvanceElement(*_root, dt);
    }

    void Document::SetValue(Element& element, UIState state, UIProperty property, const float* value)
    {
        if (TextSlotOf(property) != UINoIndex)
            return;
        if (state == UIState::Normal)
        {
            const size_t before = element.Tweens.size();
            std::erase_if(element.Tweens, [&](const Tween& tween) { return tween.Property == property && tween.FromCode; });
            if (element.Tweens.size() != before)
            {
                element.Shown.Set(property, value);
                element.Dirty = true;
                _values = true;
                Changed(property);
            }
        }
        if (!element.Own.Set(state, property, value))
            return;
        element.Dirty = true;
        _values = true;
    }

    void Document::SetText(Element& element, UIState state, UIProperty property, const char* text)
    {
        if (TextSlotOf(property) == UINoIndex || !element.Own.Set(state, property, text))
            return;
        element.Dirty = true;
        _values = true;
        if (element.Type == UIElementType::Input && property == UIProperty::Text)
        {
            const size_t length = text ? std::strlen(text) : 0;
            element.Caret = (std::min)(element.Caret, length);
            element.Mark = (std::min)(element.Mark, length);
        }
    }

    void Document::ClearValue(Element& element, UIState state, UIProperty property)
    {
        if (!element.Own.Clear(state, property))
            return;
        element.Dirty = true;
        _values = true;
    }

    void Document::SetStyle(Element& element, uint32_t style)
    {
        if (element.Style == style)
            return;
        element.Style = style;
        element.Dirty = true;
        _values = true;
    }

    void Document::StyleChanged(uint32_t style)
    {
        for (auto& entry : _elements)
        {
            if (entry.second->Style != style)
                continue;
            entry.second->Dirty = true;
            _values = true;
        }
    }

    void Document::MarkAll()
    {
        for (auto& entry : _elements)
            entry.second->Dirty = true;
        _values = true;
        _layout = true;
        _draw = true;
    }
}
