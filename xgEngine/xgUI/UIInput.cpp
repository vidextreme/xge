// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "UIDocument.h"
#include "xgEvent.h"

namespace xg::ui
{
    namespace
    {
        constexpr float WheelStep = 90.0f;

        size_t Letters(std::string_view text)
        {
            size_t count = 0;
            for (size_t at = 0; at < text.size(); ++count)
                NextCharacter(text, at);
            return count;
        }

        bool IsWord(char c) { return (static_cast<uint8_t>(c) & 0x80) != 0 || std::isalnum(static_cast<uint8_t>(c)) || c == '_'; }

        size_t WordBefore(std::string_view text, size_t at)
        {
            while (at > 0 && !IsWord(text[at - 1]))
                --at;
            while (at > 0 && IsWord(text[at - 1]))
                --at;
            return at;
        }

        size_t WordAfter(std::string_view text, size_t at)
        {
            while (at < text.size() && IsWord(text[at]))
                ++at;
            while (at < text.size() && !IsWord(text[at]))
                ++at;
            return at;
        }
    }

    bool Document::IsControl(const Element& element)
    {
        return element.Type == UIElementType::Button || element.Type == UIElementType::Slider || element.Type == UIElementType::Toggle
            || element.Type == UIElementType::Input;
    }

    bool Document::IsShown(const Element& element) const
    {
        for (const Element* at = &element; at; at = at->Parent)
            if (!at->Shown.On(UIProperty::Visible))
                return false;
        return !Has(UIDocumentFlags::Hidden);
    }

    bool Document::Focusable(const Element& element) const
    {
        return (IsControl(element) || element.Shown.On(UIProperty::Focusable)) && Enabled(element) && IsShown(element) && element.W > 0.0f && element.H > 0.0f;
    }

    void Document::Send(UIEventType type, const Element* element, float value)
    {
        _host.Send(_module, { type, _id, element ? element->Id : 0u, value });
    }

    void Document::SetHover(Element* element)
    {
        const uint32_t next = element ? element->Id : 0;
        if (next == _hover)
            return;
        if (const Element* before = Find(_hover))
            Send(UIEventType::HoverEnd, before);
        _hover = next;
        if (element)
            Send(UIEventType::HoverStart, element);
        _values = true;
    }

    void Document::SetPressed(Element* element)
    {
        const uint32_t next = element ? element->Id : 0;
        if (next == _pressed)
            return;
        _pressed = next;
        _values = true;
    }

    void Document::SetFocus(Element* element, bool visible)
    {
        const uint32_t next = element ? element->Id : 0;
        if (visible != _focusVisible)
        {
            _focusVisible = visible;
            _values = true;
        }
        if (next == _focus)
            return;
        if (const Element* before = Find(_focus))
            Send(UIEventType::FocusEnd, before);
        _focus = next;
        if (element)
        {
            Send(UIEventType::FocusStart, element);
            element->CaretTime = 0.0f;
            if (element->Type == UIElementType::Input)
            {
                element->Caret = element->Text(TextSlot::Text).size();
                element->Mark = element->Caret;
            }
            ++_moving;
            Reveal(*element);
        }
        _values = true;
        _draw = true;
    }

    void Document::SetFocusVisible(bool visible)
    {
        if (visible == _focusVisible)
            return;
        _focusVisible = visible;
        _values = true;
    }

    bool Document::Typing() const
    {
        const Element* focus = Focus();
        return focus && focus->Type == UIElementType::Input && Enabled(*focus);
    }

    void Document::FocusFirst()
    {
        Refresh();
        const auto find = [&](const auto& self, Element& element) -> Element*
        {
            if (Focusable(element))
                return &element;
            for (Element* child : element.Children)
                if (Element* found = self(self, *child))
                    return found;
            return nullptr;
        };
        if (_root)
            if (Element* first = find(find, *_root))
                SetFocus(first, true);
    }

    void Document::Reveal(Element& element)
    {
        for (Element* at = &element; at->Parent; at = at->Parent)
        {
            Element& scroll = *at->Parent;
            if (scroll.Type != UIElementType::Scroll && scroll.Type != UIElementType::List)
                continue;
            float x = 0.0f;
            float y = 0.0f;
            for (const Element* up = &element; up != &scroll; up = up->Parent)
            {
                x += up->X;
                y += up->Y;
            }
            const auto reveal = [](float& to, float start, float size, float room)
            {
                if (start < to)
                    to = start;
                else if (start + size > to + room)
                    to = start + size - room;
            };
            reveal(scroll.ScrollToX, x, element.W, scroll.W);
            reveal(scroll.ScrollToY, y, element.H, scroll.H);
            ClampScroll(scroll);
            _draw = true;
        }
    }

    void Document::SetNumber(Element& element, float value, bool send)
    {
        const Look& look = element.Shown;
        if (element.Type == UIElementType::Slider)
        {
            const float least = (std::min)(look[UIProperty::Minimum], look[UIProperty::Maximum]);
            const float most = (std::max)(look[UIProperty::Minimum], look[UIProperty::Maximum]);
            const float step = look[UIProperty::Step];
            if (step > 0.0f)
                value = look[UIProperty::Minimum] + std::round((value - look[UIProperty::Minimum]) / step) * step;
            value = (std::clamp)(value, least, most);
        }
        const ValueSet::Number* own = element.Own.Find(UIState::Normal, UIProperty::Value);
        const float before = own ? own->Value[0] : look[UIProperty::Value];
        if (before == value)
            return;
        SetValue(element, UIState::Normal, UIProperty::Value, &value);
        if (send)
            Send(UIEventType::ValueChanged, &element, value);
    }

    void Document::Activate(Element& element)
    {
        if (element.Type == UIElementType::Toggle)
        {
            const ValueSet::Number* own = element.Own.Find(UIState::Normal, UIProperty::Value);
            SetNumber(element, own && own->Value[0] > 0.5f ? 0.0f : 1.0f, true);
        }
        Send(UIEventType::Click, &element);
    }

    size_t Document::CaretAt(Element& element, float x)
    {
        const Look& look = element.Shown;
        const float left = look[UIProperty::PaddingStart] + look[UIProperty::OutlineWidth];
        const float width = element.W - left - look[UIProperty::PaddingEnd] - look[UIProperty::OutlineWidth];
        const std::string& text = element.Text(TextSlot::Text);
        const float length = CaretX(element, text.size());
        const int32_t align = length < width ? look.Choice(UIProperty::TextAlign) : 0;
        const float start = align == 1 ? left + (width - length) * 0.5f : align == 2 ? left + width - length : left - element.TextScroll;
        size_t best = 0;
        float distance = std::abs(x - start);
        for (size_t at = 0; at < text.size();)
        {
            NextCharacter(text, at);
            const float away = std::abs(x - start - CaretX(element, at));
            if (away < distance)
            {
                distance = away;
                best = at;
            }
        }
        return best;
    }

    void Document::PointerDown(Element& element, float x, float y, bool extend)
    {
        if (!Enabled(element))
            return;
        SetPressed(&element);
        if (element.Type == UIElementType::Input)
        {
            SetFocus(&element, _focusVisible);
            float localX = 0.0f;
            float localY = 0.0f;
            if (ToLocal(element, x, y, localX, localY))
            {
                element.Caret = CaretAt(element, localX);
                if (!extend)
                    element.Mark = element.Caret;
                element.CaretTime = 0.0f;
                _draw = true;
            }
        }
        else if (Has(UIDocumentFlags::Modal) && Focusable(element))
            SetFocus(&element, _focusVisible);
        else if (Focus() && Focus()->Type == UIElementType::Input)
            SetFocus(nullptr, false);
        if (element.Type == UIElementType::Slider)
            PointerHeld(element, x, y);
    }

    void Document::PointerHeld(Element& element, float x, float y)
    {
        float localX = 0.0f;
        float localY = 0.0f;
        if (!Enabled(element) || !ToLocal(element, x, y, localX, localY))
            return;
        if (element.Type == UIElementType::Slider)
        {
            const float knob = (std::min)(element.H, element.W);
            const float room = (std::max)(element.W - knob, 1.0f);
            float share = (std::clamp)((localX - knob * 0.5f) / room, 0.0f, 1.0f);
            if (Has(UIDocumentFlags::RightToLeft))
                share = 1.0f - share;
            const float least = element.Shown[UIProperty::Minimum];
            SetNumber(element, least + (element.Shown[UIProperty::Maximum] - least) * share, true);
        }
        else if (element.Type == UIElementType::Input)
        {
            const size_t caret = CaretAt(element, localX);
            if (caret != element.Caret)
            {
                element.Caret = caret;
                element.CaretTime = 0.0f;
                _draw = true;
            }
        }
    }

    void Document::PointerUp(Element& element, bool inside)
    {
        SetPressed(nullptr);
        if (inside && Enabled(element) && element.Type != UIElementType::Slider && element.Type != UIElementType::Scroll && element.Type != UIElementType::List)
            Activate(element);
    }

    void Document::ScrollTo(Element& element, float x, float y)
    {
        Refresh();
        element.ScrollToX = x;
        element.ScrollToY = y;
        ClampScroll(element);
        ++_moving;
        _draw = true;
    }

    bool Document::Wheel(Element* element, float x, float y)
    {
        for (Element* at = element; at; at = at->Parent)
        {
            if (at->Type != UIElementType::Scroll && at->Type != UIElementType::List)
                continue;
            const bool wide = at->ContentW > at->W + 0.5f;
            const bool tall = at->ContentH > at->H + 0.5f;
            const float beforeX = at->ScrollToX;
            const float beforeY = at->ScrollToY;
            if (wide)
                at->ScrollToX += (x + (tall ? 0.0f : -y)) * WheelStep;
            if (tall)
                at->ScrollToY -= y * WheelStep;
            ClampScroll(*at);
            if (at->ScrollToX != beforeX || at->ScrollToY != beforeY)
            {
                ++_moving;
                _draw = true;
                return true;
            }
        }
        return false;
    }

    bool Document::Navigate(UICommand command)
    {
        Element* focus = Focus();
        if (!focus || !Focusable(*focus))
        {
            FocusFirst();
            return Focus() != nullptr;
        }
        const UIProperty given = command == UICommand::Up ? UIProperty::NavigateUp : command == UICommand::Down ? UIProperty::NavigateDown
            : command == UICommand::Left ? UIProperty::NavigateStart : UIProperty::NavigateEnd;
        if (command != UICommand::Next && command != UICommand::Previous)
            if (Element* named = Find(static_cast<uint32_t>(focus->Shown[given])))
                if (Focusable(*named))
                {
                    SetFocus(named, true);
                    return true;
                }

        std::vector<Element*> all;
        const auto collect = [&](const auto& self, Element& element) -> void
        {
            if (Focusable(element))
                all.push_back(&element);
            for (Element* child : element.Children)
                self(self, *child);
        };
        collect(collect, *_root);
        if (command == UICommand::Next || command == UICommand::Previous)
        {
            const auto at = std::find(all.begin(), all.end(), focus);
            if (at == all.end() || all.size() < 2)
                return true;
            const size_t index = static_cast<size_t>(at - all.begin());
            SetFocus(all[(index + (command == UICommand::Next ? 1 : all.size() - 1)) % all.size()], true);
            return true;
        }

        const auto rectOf = [&](const Element& element, float* rect)
        {
            UIElementInfo info = {};
            Info(element, info);
            rect[0] = rect[2] = info.Corners[0];
            rect[1] = rect[3] = info.Corners[1];
            for (int i = 1; i < 4; ++i)
            {
                rect[0] = (std::min)(rect[0], info.Corners[i * 2]);
                rect[1] = (std::min)(rect[1], info.Corners[i * 2 + 1]);
                rect[2] = (std::max)(rect[2], info.Corners[i * 2]);
                rect[3] = (std::max)(rect[3], info.Corners[i * 2 + 1]);
            }
        };
        const bool sideways = command == UICommand::Left || command == UICommand::Right;
        const float sign = command == UICommand::Down || command == UICommand::Right ? 1.0f : -1.0f;
        const int along = sideways ? 0 : 1;
        const int across = sideways ? 1 : 0;
        float from[4];
        rectOf(*focus, from);
        Element* best = nullptr;
        float least = 0.0f;
        for (Element* candidate : all)
        {
            if (candidate == focus)
                continue;
            float to[4];
            rectOf(*candidate, to);
            const float ahead = ((to[along] + to[along + 2]) - (from[along] + from[along + 2])) * 0.5f * sign;
            if (ahead <= 0.5f)
                continue;
            const float gap = (std::max)(sign > 0.0f ? to[along] - from[along + 2] : from[along] - to[along + 2], 0.0f);
            const float beside = (std::max)({ to[across] - from[across + 2], from[across] - to[across + 2], 0.0f });
            const float middle = std::abs((to[across] + to[across + 2]) - (from[across] + from[across + 2])) * 0.5f;
            const float score = gap + beside * 3.0f + middle * 0.1f + ahead * 0.01f;
            if (!best || score < least)
            {
                best = candidate;
                least = score;
            }
        }
        if (best)
            SetFocus(best, true);
        return true;
    }

    bool Document::Command(UICommand command)
    {
        if (!_root || command == UICommand::None)
            return false;
        Refresh();
        Element* focus = Focus();
        switch (command)
        {
        case UICommand::Submit:
            if (!focus || !Focusable(*focus))
            {
                FocusFirst();
                return Focus() != nullptr;
            }
            if (focus->Type == UIElementType::Input)
                Send(UIEventType::Submit, focus);
            else if (focus->Type != UIElementType::Slider)
                Activate(*focus);
            return true;
        case UICommand::Back:
            if (Typing())
            {
                SetFocus(nullptr, false);
                return true;
            }
            Send(UIEventType::Back, nullptr);
            return true;
        case UICommand::Left:
        case UICommand::Right:
            if (focus && focus->Type == UIElementType::Slider && Focusable(*focus))
            {
                const float range = focus->Shown[UIProperty::Maximum] - focus->Shown[UIProperty::Minimum];
                const float step = focus->Shown[UIProperty::Step] > 0.0f ? focus->Shown[UIProperty::Step] : range * 0.05f;
                const bool more = (command == UICommand::Right) != Has(UIDocumentFlags::RightToLeft);
                SetNumber(*focus, focus->Shown[UIProperty::Value] + (more ? step : -step), true);
                return true;
            }
            return Navigate(command);
        default:
            return Navigate(command);
        }
    }

    void Document::Replace(Element& element, std::string_view text)
    {
        std::string value = element.Text(TextSlot::Text);
        const size_t first = (std::min)({ element.Caret, element.Mark, value.size() });
        const size_t last = (std::min)((std::max)(element.Caret, element.Mark), value.size());
        std::string added;
        const int32_t most = element.Shown.Choice(UIProperty::MaxLength);
        size_t room = most > 0 ? static_cast<size_t>(most) : SIZE_MAX;
        const size_t kept = Letters(std::string_view(value).substr(0, first)) + Letters(std::string_view(value).substr(last));
        room = room > kept ? room - kept : 0;
        for (size_t at = 0; at < text.size() && room > 0;)
        {
            const size_t start = at;
            const uint32_t c = NextCharacter(text, at);
            if (c < 0x20 || c == 0x7F || c == 0xFFFD)
                continue;
            added.append(text.substr(start, at - start));
            --room;
        }
        if (first == last && added.empty())
            return;
        value.replace(first, last - first, added);
        const size_t caret = first + added.size();
        SetText(element, UIState::Normal, UIProperty::Text, value.c_str());
        Refresh();
        element.Caret = caret;
        element.Mark = caret;
        element.CaretTime = 0.0f;
        _draw = true;
        Send(UIEventType::TextChanged, &element);
    }

    void Document::Type(std::string_view text)
    {
        Refresh();
        if (Typing())
            Replace(*Focus(), text);
    }

    bool Document::Edit(uint32_t key, bool shift, bool control, std::string* clipboard, const char* paste)
    {
        Refresh();
        if (!Typing())
            return false;
        Element& element = *Focus();
        const std::string text = element.Text(TextSlot::Text);
        const size_t first = (std::min)(element.Caret, element.Mark);
        const size_t last = (std::max)(element.Caret, element.Mark);
        const bool secret = element.Shown.On(UIProperty::Password);
        const auto move = [&](size_t to)
        {
            element.Caret = to;
            if (!shift)
                element.Mark = to;
            element.CaretTime = 0.0f;
            _draw = true;
        };
        const auto copy = [&]
        {
            if (clipboard && first != last && !secret)
                *clipboard = text.substr(first, last - first);
        };
        size_t next = element.Caret;
        if (next < text.size())
            NextCharacter(text, next);
        switch (static_cast<xgKey>(key))
        {
        case xgKey::Left:
            move(!shift && first != last ? first : control ? WordBefore(text, element.Caret) : PreviousCharacter(text, element.Caret));
            return true;
        case xgKey::Right:
            move(!shift && first != last ? last : control ? WordAfter(text, element.Caret) : next);
            return true;
        case xgKey::Home:
            move(0);
            return true;
        case xgKey::End:
            move(text.size());
            return true;
        case xgKey::Backspace:
            if (first == last)
                element.Mark = control ? WordBefore(text, element.Caret) : PreviousCharacter(text, element.Caret);
            Replace(element, {});
            return true;
        case xgKey::Delete:
            if (first == last)
                element.Mark = control ? WordAfter(text, element.Caret) : next;
            Replace(element, {});
            return true;
        case xgKey::A:
            if (!control)
                return false;
            element.Mark = 0;
            element.Caret = text.size();
            _draw = true;
            return true;
        case xgKey::C:
            if (control)
                copy();
            return control;
        case xgKey::X:
            if (control && !secret)
            {
                copy();
                Replace(element, {});
            }
            return control;
        case xgKey::V:
            if (control && paste)
                Replace(element, paste);
            return control;
        default:
            return false;
        }
    }
}
