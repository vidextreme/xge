// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "UISystemImpl.h"
#include "UISystemFactory.h"
#include "xgEvent.h"
#include "xgInput.h"
#include "xgLog.h"
#include "xgWindow.h"

namespace xg::ui
{
    namespace
    {
        constexpr size_t MaxEvents = 4096;
        constexpr float FirstRepeat = 0.4f;
        constexpr float NextRepeat = 0.11f;
        constexpr float StickOn = 0.6f;
        constexpr float StickOff = 0.4f;
        constexpr uint32_t LeftButton = 1u << static_cast<uint32_t>(xgMouseButton::Left);

        using Clock = std::chrono::steady_clock;

        float Milliseconds(Clock::time_point from) { return std::chrono::duration<float, std::milli>(Clock::now() - from).count(); }

        bool ValidState(UIState state) { return static_cast<uint32_t>(state) < StateCount; }
        bool ValidProperty(UIProperty property) { return static_cast<uint32_t>(property) < PropertyCount; }

        UICommand CommandOf(xgKey key, bool shift)
        {
            switch (key)
            {
            case xgKey::Up: return UICommand::Up;
            case xgKey::Down: return UICommand::Down;
            case xgKey::Left: return UICommand::Left;
            case xgKey::Right: return UICommand::Right;
            case xgKey::Tab: return shift ? UICommand::Previous : UICommand::Next;
            case xgKey::Enter:
            case xgKey::KeypadEnter:
            case xgKey::Space: return UICommand::Submit;
            case xgKey::Escape: return UICommand::Back;
            default: return UICommand::None;
            }
        }

        UICommand CommandOf(GamepadButton button)
        {
            switch (button)
            {
            case GamepadButton::DpadUp: return UICommand::Up;
            case GamepadButton::DpadDown: return UICommand::Down;
            case GamepadButton::DpadLeft: return UICommand::Left;
            case GamepadButton::DpadRight: return UICommand::Right;
            case GamepadButton::South: return UICommand::Submit;
            case GamepadButton::East: return UICommand::Back;
            default: return UICommand::None;
            }
        }

        bool Repeats(UICommand command) { return command >= UICommand::Up && command <= UICommand::Right; }
    }

    UISystemImpl::UISystemImpl(ResourceSystem* resources, uint32_t moduleId) : _resources(resources), _moduleId(moduleId)
    {
        _text.SetResources(resources);
    }

    UISystemImpl::~UISystemImpl() = default;

    void UISystemImpl::Shutdown()
    {
        _documents.clear();
        DetachRenderer();
        _styles.clear();
        _events.clear();
        _resources = nullptr;
        _text.SetResources(nullptr);
    }

    const Style* UISystemImpl::FindStyle(uint32_t id) const
    {
        const auto found = _styles.find(id);
        return found != _styles.end() ? &found->second : nullptr;
    }

    Document* UISystemImpl::FindDocument(uint32_t id) const
    {
        for (const auto& document : _documents)
            if (document->Id() == id)
                return document.get();
        return nullptr;
    }

    Element* UISystemImpl::FindElement(uint32_t document, uint32_t element, Document** owner) const
    {
        Document* found = FindDocument(document);
        if (owner)
            *owner = found;
        return found ? found->Find(element) : nullptr;
    }

    std::vector<Document*> UISystemImpl::Sorted() const
    {
        std::vector<Document*> sorted;
        for (const auto& document : _documents)
            sorted.push_back(document.get());
        std::reverse(sorted.begin(), sorted.end());
        std::stable_sort(sorted.begin(), sorted.end(), [](const Document* a, const Document* b) { return a->Desc.Order > b->Desc.Order; });
        return sorted;
    }

    std::vector<Document*> UISystemImpl::InputDocuments(bool scene) const
    {
        std::vector<Document*> documents = Sorted();
        std::erase_if(documents, [scene](const Document* document)
            { return !document->Shown() || document->Desc.View != 0 || document->Has(UIDocumentFlags::NoInput) || (document->OnSurface() && (!scene || document->Surface.Size == 0)); });
        std::stable_partition(documents.begin(), documents.end(), [](const Document* document) { return !document->OnSurface(); });
        return documents;
    }

    Document* UISystemImpl::FocusDocument(bool forBack) const
    {
        for (Document* document : InputDocuments(true))
        {
            if (document->Focus() || (document->Has(UIDocumentFlags::Modal) && !document->OnSurface()))
                return document;
            if (forBack && !document->OnSurface() && document->Has(UIDocumentFlags::CloseOnBack))
                return document;
        }
        return nullptr;
    }

    uint32_t UISystemImpl::CreateDocument(uint32_t moduleId, const UIDocumentDesc* desc)
    {
        if (!desc || desc->Size < sizeof(UIDocumentDesc))
            return 0;
        _documents.push_back(std::make_unique<Document>(*this, ++_nextId, moduleId));
        _documents.back()->Desc = *desc;
        _order = true;
        return _documents.back()->Id();
    }

    bool UISystemImpl::SetDocument(uint32_t document, const UIDocumentDesc* desc)
    {
        Document* found = FindDocument(document);
        if (!found || !desc || desc->Size < sizeof(UIDocumentDesc))
            return false;
        if (std::memcmp(&found->Desc, desc, sizeof(UIDocumentDesc)) == 0)
            return true;
        const bool mirrored = found->Has(UIDocumentFlags::RightToLeft);
        found->Desc = *desc;
        if (mirrored != found->Has(UIDocumentFlags::RightToLeft))
            found->MarkLayout();
        if (found->Has(UIDocumentFlags::Hidden))
        {
            found->SetHover(nullptr);
            found->SetPressed(nullptr);
        }
        found->MarkDraw();
        _order = true;
        return true;
    }

    void UISystemImpl::DestroyDocument(uint32_t document)
    {
        std::erase_if(_documents, [document](const auto& entry) { return entry->Id() == document; });
        _sentPointers.erase(document);
        _order = true;
    }

    void UISystemImpl::ReleaseModule(uint32_t moduleId)
    {
        std::erase_if(_documents, [moduleId](const auto& entry) { return entry->Module() == moduleId; });
        std::erase_if(_areas, [moduleId](const Area& entry) { return entry.Module == moduleId; });
        std::erase_if(_styles, [moduleId](const auto& entry) { return entry.second.Module == moduleId; });
        _events.erase(moduleId);
        _order = true;
    }

    uint32_t UISystemImpl::CreateElement(uint32_t document, uint32_t parent, UIElementType type, uint32_t index)
    {
        Document* found = FindDocument(document);
        if (!found || static_cast<uint32_t>(type) >= static_cast<uint32_t>(UIElementType::Count))
            return 0;
        Element* owner = found->Find(parent);
        if (parent != 0 && !owner)
            return 0;
        return found->Create(++_nextId, owner, type, index)->Id;
    }

    void UISystemImpl::DestroyElement(uint32_t document, uint32_t element)
    {
        Document* owner = nullptr;
        if (Element* found = FindElement(document, element, &owner))
            owner->Destroy(found);
    }

    bool UISystemImpl::MoveElement(uint32_t document, uint32_t element, uint32_t parent, uint32_t index)
    {
        Document* owner = nullptr;
        Element* found = FindElement(document, element, &owner);
        return found && owner->Move(found, owner->Find(parent), index);
    }

    void UISystemImpl::SetValue(uint32_t document, uint32_t element, UIState state, UIProperty property, const float* value)
    {
        Document* owner = nullptr;
        Element* found = FindElement(document, element, &owner);
        if (found && value && ValidState(state) && ValidProperty(property))
            owner->SetValue(*found, state, property, value);
    }

    void UISystemImpl::SetText(uint32_t document, uint32_t element, UIState state, UIProperty property, const char* text)
    {
        Document* owner = nullptr;
        Element* found = FindElement(document, element, &owner);
        if (found && ValidState(state) && ValidProperty(property))
            owner->SetText(*found, state, property, text);
    }

    void UISystemImpl::ClearValue(uint32_t document, uint32_t element, UIState state, UIProperty property)
    {
        Document* owner = nullptr;
        if (Element* found = FindElement(document, element, &owner))
            owner->ClearValue(*found, state, property);
    }

    bool UISystemImpl::GetValue(uint32_t document, uint32_t element, UIProperty property, float* value) const
    {
        Document* owner = nullptr;
        const Element* found = FindElement(document, element, &owner);
        if (!found || !value || !ValidProperty(property) || TextSlotOf(property) != UINoIndex)
            return false;
        owner->Refresh();
        found->Shown.Get(property, value);
        return true;
    }

    uint32_t UISystemImpl::GetText(uint32_t document, uint32_t element, UIProperty property, char* text, uint32_t capacity) const
    {
        Document* owner = nullptr;
        const Element* found = FindElement(document, element, &owner);
        const uint32_t slot = ValidProperty(property) ? TextSlotOf(property) : UINoIndex;
        if (!found || slot == UINoIndex)
            return 0;
        owner->Refresh();
        const std::string& value = found->Texts[slot];
        if (text && capacity > 0)
        {
            const size_t length = (std::min)(value.size(), static_cast<size_t>(capacity) - 1);
            std::memcpy(text, value.data(), length);
            text[length] = '\0';
        }
        return static_cast<uint32_t>(value.size());
    }

    void UISystemImpl::SetCustomState(uint32_t document, uint32_t element, UIState state, bool on)
    {
        Document* owner = nullptr;
        Element* found = FindElement(document, element, &owner);
        if (!found || state < UIState::Custom0 || state > UIState::Custom7)
            return;
        found->Custom = on ? found->Custom | StateBit(state) : found->Custom & ~StateBit(state);
        owner->MarkValues();
    }

    void UISystemImpl::SetShownState(uint32_t document, uint32_t element, UIState state)
    {
        Document* owner = nullptr;
        Element* found = FindElement(document, element, &owner);
        if (!found || !ValidState(state))
            return;
        found->Forced = state;
        owner->MarkValues();
    }

    uint32_t UISystemImpl::CreateStyle(uint32_t moduleId)
    {
        const uint32_t id = ++_nextId;
        _styles[id].Module = moduleId;
        return id;
    }

    void UISystemImpl::DestroyStyle(uint32_t style)
    {
        if (_styles.erase(style) == 0)
            return;
        for (const auto& document : _documents)
            document->StyleChanged(style);
    }

    void UISystemImpl::ClearStyle(uint32_t style)
    {
        const auto found = _styles.find(style);
        if (found == _styles.end())
            return;
        found->second = { found->second.Module };
        for (const auto& document : _documents)
            document->StyleChanged(style);
    }

    void UISystemImpl::SetStyleValue(uint32_t style, UIState state, UIProperty property, const float* value)
    {
        const auto found = _styles.find(style);
        if (found == _styles.end() || !value || !ValidState(state) || !ValidProperty(property) || TextSlotOf(property) != UINoIndex)
            return;
        if (found->second.Values.Set(state, property, value))
            for (const auto& document : _documents)
                document->StyleChanged(style);
    }

    void UISystemImpl::SetStyleText(uint32_t style, UIState state, UIProperty property, const char* text)
    {
        const auto found = _styles.find(style);
        if (found == _styles.end() || !ValidState(state) || !ValidProperty(property) || TextSlotOf(property) == UINoIndex)
            return;
        if (found->second.Values.Set(state, property, text))
            for (const auto& document : _documents)
                document->StyleChanged(style);
    }

    void UISystemImpl::SetStyleTransition(uint32_t style, UIState state, float seconds, float delay, int32_t ease)
    {
        const auto found = _styles.find(style);
        if (found != _styles.end() && ValidState(state))
            found->second.Transitions[static_cast<uint32_t>(state)] = { (std::max)(seconds, 0.0f), (std::max)(delay, 0.0f), ease };
    }

    void UISystemImpl::SetElementStyle(uint32_t document, uint32_t element, uint32_t style)
    {
        Document* owner = nullptr;
        if (Element* found = FindElement(document, element, &owner))
            owner->SetStyle(*found, style);
    }

    void UISystemImpl::Animate(uint32_t document, uint32_t element, UIProperty property, const float* to, float seconds, float delay, int32_t ease, bool hold)
    {
        Document* owner = nullptr;
        Element* found = FindElement(document, element, &owner);
        if (found && to && ValidProperty(property))
            owner->Animate(*found, property, to, seconds, delay, ease, hold);
    }

    void UISystemImpl::ShowValue(uint32_t document, uint32_t element, UIProperty property, const float* value)
    {
        Document* owner = nullptr;
        Element* found = FindElement(document, element, &owner);
        if (found && value && ValidProperty(property))
            owner->ShowValue(*found, property, value);
    }

    bool UISystemImpl::GetRestValue(uint32_t document, uint32_t element, UIProperty property, float* value)
    {
        Document* owner = nullptr;
        Element* found = FindElement(document, element, &owner);
        if (!found || !value || !ValidProperty(property))
            return false;
        owner->Refresh();
        found->Target.Get(property, value);
        return true;
    }

    void UISystemImpl::StopAnimation(uint32_t document, uint32_t element, UIProperty property)
    {
        Document* owner = nullptr;
        Element* found = FindElement(document, element, &owner);
        if (found && ValidProperty(property))
            owner->StopAnimation(*found, property);
    }

    bool UISystemImpl::GetElementInfo(uint32_t document, uint32_t element, UIElementInfo* info)
    {
        Document* owner = nullptr;
        const Element* found = FindElement(document, element, &owner);
        if (!found || !info || info->Size < sizeof(UIElementInfo))
            return false;
        owner->Refresh();
        owner->Info(*found, *info);
        return true;
    }

    bool UISystemImpl::GetDocumentSize(uint32_t document, float* width, float* height, float* scale)
    {
        const Document* found = FindDocument(document);
        if (!found)
            return false;
        if (width)
            *width = found->Width();
        if (height)
            *height = found->Height();
        if (scale)
            *scale = found->Scale();
        return true;
    }

    uint32_t UISystemImpl::HitTest(uint32_t document, float x, float y, bool blocking)
    {
        Document* found = FindDocument(document);
        if (!found)
            return 0;
        const Element* hit = found->HitTest(x * found->Scale(), y * found->Scale(), blocking);
        return hit ? hit->Id : 0;
    }

    bool UISystemImpl::Point(PointerContext& context, const std::vector<Document*>& documents, float x, float y, float wheelX, float wheelY, uint32_t buttons,
        bool inside, bool extend)
    {
        Document* over = nullptr;
        Element* target = nullptr;
        if (inside)
            for (Document* document : documents)
            {
                target = document->HitTest(x, y, true);
                if (target || (document->Has(UIDocumentFlags::Modal) && !document->OnSurface()))
                {
                    over = document;
                    break;
                }
            }

        Document* pressed = FindDocument(context.PressDocument);
        Element* held = pressed ? pressed->Find(context.PressElement) : nullptr;
        if (Document* before = FindDocument(context.HoverDocument); before && before != over)
            before->SetHover(nullptr);
        context.HoverDocument = over ? over->Id() : 0;
        if (over)
            over->SetHover(held && held != target ? nullptr : target);

        const bool down = (buttons & LeftButton) != 0;
        const bool was = (context.Buttons & LeftButton) != 0;
        context.Buttons = buttons;
        if (down && !was)
        {
            for (Document* document : documents)
                if (document != over && document->Typing())
                    document->SetFocus(nullptr, false);
            if (target)
            {
                context.PressDocument = over->Id();
                context.PressElement = target->Id;
                over->PointerDown(*target, x, y, extend);
            }
            else if (over && over->Typing())
                over->SetFocus(nullptr, false);
        }
        else if (down && held)
            pressed->PointerHeld(*held, x, y);
        else if (!down && was)
        {
            context.PressDocument = 0;
            context.PressElement = 0;
            if (held)
                pressed->PointerUp(*held, held == target);
        }
        if (over && target && (wheelX != 0.0f || wheelY != 0.0f))
            over->Wheel(target, wheelX, wheelY);
        return over != nullptr;
    }

    void UISystemImpl::SendPointer(uint32_t document, const UIPointer* pointer)
    {
        Document* found = FindDocument(document);
        if (!found || !pointer)
            return;
        found->Refresh();
        Point(_sentPointers[document], { found }, pointer->X * found->Scale(), pointer->Y * found->Scale(), pointer->WheelX, pointer->WheelY,
            (pointer->Buttons & 1u) != 0 ? LeftButton : 0u, pointer->Inside != 0, false);
    }

    void UISystemImpl::SendCommand(uint32_t document, UICommand command)
    {
        Document* found = FindDocument(document);
        if (!found)
            return;
        found->SetFocusVisible(true);
        found->Command(command);
    }

    void UISystemImpl::SendText(uint32_t document, const char* text)
    {
        Document* found = FindDocument(document);
        if (found && text)
            found->Type(text);
    }

    void UISystemImpl::SetFocus(uint32_t document, uint32_t element)
    {
        Document* found = FindDocument(document);
        if (!found)
            return;
        found->Refresh();
        Element* target = found->Find(element);
        if (target && !found->Focusable(*target))
            return;
        found->SetFocus(target, target && _device != UIDevice::Mouse);
        for (const auto& other : _documents)
            if (target && other.get() != found && other->Desc.View == found->Desc.View && (found->OnSurface() || other->OnSurface()) && other->Focus())
                other->SetFocus(nullptr, false);
    }

    void UISystemImpl::ScrollTo(uint32_t document, uint32_t element, float x, float y)
    {
        Document* owner = nullptr;
        if (Element* found = FindElement(document, element, &owner))
            owner->ScrollTo(*found, x, y);
    }

    void UISystemImpl::Send(uint32_t module, const UIEvent& event)
    {
        std::vector<UIEvent>& queue = _events[module];
        if (queue.size() >= MaxEvents)
            queue.erase(queue.begin(), queue.begin() + MaxEvents / 2);
        queue.push_back(event);
    }

    uint32_t UISystemImpl::TakeEvents(uint32_t moduleId, UIEvent* events, uint32_t capacity)
    {
        const auto found = _events.find(moduleId);
        if (found == _events.end() || !events)
            return 0;
        std::vector<UIEvent>& queue = found->second;
        const size_t count = (std::min)(queue.size(), static_cast<size_t>(capacity));
        std::copy(queue.begin(), queue.begin() + static_cast<ptrdiff_t>(count), events);
        queue.erase(queue.begin(), queue.begin() + static_cast<ptrdiff_t>(count));
        return static_cast<uint32_t>(count);
    }

    void UISystemImpl::GetStatus(UIStatus* status) const
    {
        if (!status || status->Size < sizeof(UIStatus))
            return;
        UIStatus result = {};
        result.Size = sizeof(UIStatus);
        result.Device = _device;
        result.Cursor = _cursor;
        result.PointerOverUI = _pointerOver ? 1u : 0u;
        if (const Document* focus = FocusDocument(false))
        {
            result.FocusDocument = focus->Id();
            result.FocusElement = focus->Focus() ? focus->Focus()->Id : 0;
        }
        if (const Document* hover = FindDocument(_pointer.HoverDocument != 0 ? _pointer.HoverDocument : _scenePointer.HoverDocument))
        {
            result.HoverDocument = hover->Id();
            result.HoverElement = hover->Hover() ? hover->Hover()->Id : 0;
        }
        result.Typing = _typing ? 1u : 0u;
        result.Documents = static_cast<uint32_t>(_documents.size());
        for (const auto& document : _documents)
        {
            result.Elements += document->Count();
            result.Primitives += document->PrimitiveCount();
        }
        result.ViewWidth = _primarySize[0];
        result.ViewHeight = _primarySize[1];
        result.LayoutMs = _layoutMs;
        result.DrawMs = _drawMs;
        *status = result;
    }

    uint32_t UISystemImpl::GetDocuments(uint32_t* documents, uint32_t capacity) const
    {
        uint32_t count = 0;
        for (const Document* document : Sorted())
        {
            if (!document->Shown() || document->Desc.View != 0)
                continue;
            if (documents && count < capacity)
                documents[count] = document->Id();
            ++count;
        }
        return count;
    }

    void UISystemImpl::SetReferenceSize(float width, float height)
    {
        if (width > 0.0f && height > 0.0f)
        {
            _reference[0] = width;
            _reference[1] = height;
        }
    }

    void UISystemImpl::SetFallbackFonts(const ResourceGUID* fonts, uint32_t count)
    {
        _text.SetFallbacks(fonts, fonts ? count : 0);
    }

    void UISystemImpl::SetUserScale(float scale) { _userScale = (std::clamp)(scale, 0.25f, 4.0f); }

    void UISystemImpl::SetSafeArea(const float* insets)
    {
        for (int i = 0; i < 4; ++i)
            _safe[i] = insets ? (std::max)(insets[i], 0.0f) : 0.0f;
    }

    void UISystemImpl::SetGameViewRect(uint64_t view, float x, float y, float width, float height)
    {
        std::erase_if(_rects, [view](const Rect& rect) { return rect.View == view; });
        if (width > 0.0f && height > 0.0f)
            _rects.push_back({ view, x, y, width, height });
    }

    void UISystemImpl::SetInputActive(bool active)
    {
        _inputActive = active;
        if (!active)
            _cursorWish = UICursorMode::Normal;
    }

    void UISystemImpl::SetDevice(UIDevice device)
    {
        if (device == _device)
            return;
        const bool icons = (device == UIDevice::Gamepad) != (_device == UIDevice::Gamepad);
        _device = device;
        if (icons)
            for (const auto& document : _documents)
                document->MarkLayout();
    }

    bool UISystemImpl::Send(UICommand command)
    {
        Document* document = FocusDocument(command == UICommand::Back);
        if (!document)
            return false;
        document->SetFocusVisible(true);
        return document->Command(command);
    }

    void UISystemImpl::UpdateInput(InputSystem* input, Window* window, const xgEvent* events, int32_t eventCount, float dt)
    {
        const std::vector<Document*> documents = InputDocuments(false);
        const bool active = _inputActive && !(input && input->IsGameBlocked()) && (!window || window->IsFocused());
        const bool wantsPointer = std::any_of(documents.begin(), documents.end(), [](const Document* document) { return document->Has(UIDocumentFlags::Pointer); });
        const UICursorMode cursor = !active || wantsPointer ? UICursorMode::Normal : _cursorWish;
        if (cursor != _cursor)
        {
            _cursor = cursor;
            if (window)
                window->SetCursorMode(static_cast<CursorMode>(cursor));
        }

        const Rect* rect = _rects.empty() ? nullptr : &_rects.front();
        const auto toView = [&](float& x, float& y)
        {
            x = _mouse[0];
            y = _mouse[1];
            if (rect)
            {
                x = (x - rect->X) * (_primarySize[0] > 0.0f ? _primarySize[0] / rect->Width : 1.0f);
                y = (y - rect->Y) * (_primarySize[1] > 0.0f ? _primarySize[1] / rect->Height : 1.0f);
            }
            return _hasMouse && _cursor == UICursorMode::Normal && x >= 0.0f && y >= 0.0f && x < _primarySize[0] && y < _primarySize[1];
        };
        const auto point = [&](float wheelX, float wheelY)
        {
            float x = 0.0f;
            float y = 0.0f;
            const bool inView = toView(x, y);
            const bool held = _scenePointer.PressDocument != 0;
            const bool pressed = (_mouseButtons & LeftButton) != 0 && (_pointer.Buttons & LeftButton) == 0;
            const bool over = Point(_pointer, documents, x, y, wheelX, wheelY, _mouseButtons, inView && active && !held, _shift);
            bool free = active && _pointer.PressDocument == 0 && _pointerSource != UIPointerSource::Mouse;
            if (_pointerSource == UIPointerSource::ScreenCenter || (_pointerSource == UIPointerSource::Mouse && _cursor == UICursorMode::Locked))
            {
                x = _primarySize[0] * 0.5f;
                y = _primarySize[1] * 0.5f;
                free = active && _pointer.PressDocument == 0;
            }
            else if (_pointerSource == UIPointerSource::Mouse)
                free = active && inView && !over && _pointer.PressDocument == 0;
            const bool scene = PointScene(x, y, wheelX, wheelY, _mouseButtons | (_rayPressed ? LeftButton : 0u), free, _shift);
            if (pressed)
                for (const auto& document : _documents)
                    if (document->Desc.View == 0 && document->OnSurface() && document->Typing() && document->Id() != _scenePointer.PressDocument)
                        document->SetFocus(nullptr, false);
            _pointerOver = over || scene;
        };

        InputConsume consume = {};
        const auto takeKey = [&](xgKey key) { consume.Keys[static_cast<uint32_t>(key) >> 5] |= 1u << (static_cast<uint32_t>(key) & 31u); };
        float wheel[2] = {};
        for (int32_t i = 0; i < eventCount; ++i)
        {
            const xgEvent& event = events[i];
            switch (event.Type)
            {
            case xgEventType::MouseMove:
                if (_mouse[0] != static_cast<float>(event.MouseMove.X) || _mouse[1] != static_cast<float>(event.MouseMove.Y))
                    SetDevice(UIDevice::Mouse);
                _mouse[0] = static_cast<float>(event.MouseMove.X);
                _mouse[1] = static_cast<float>(event.MouseMove.Y);
                _hasMouse = true;
                break;
            case xgEventType::MouseLeave:
                _hasMouse = false;
                break;
            case xgEventType::MouseButtonDown:
            case xgEventType::MouseButtonUp:
            {
                const uint32_t bit = 1u << static_cast<uint32_t>(event.MouseButton.Button);
                const bool down = event.Type == xgEventType::MouseButtonDown;
                SetDevice(UIDevice::Mouse);
                if (down)
                    point(0.0f, 0.0f);
                _mouseButtons = down ? _mouseButtons | bit : _mouseButtons & ~bit;
                point(0.0f, 0.0f);
                if (down && _pointerOver)
                    _takenButtons |= bit;
                break;
            }
            case xgEventType::MouseWheel:
                wheel[0] += event.MouseWheel.X;
                wheel[1] += event.MouseWheel.Y;
                break;
            case xgEventType::WindowFocusLost:
                _mouseButtons = 0;
                _shift = false;
                _control = false;
                _held = UICommand::None;
                _stick[0] = 0.0f;
                _stick[1] = 0.0f;
                break;
            case xgEventType::KeyDown:
            {
                const xgKey key = event.Key.Code;
                _shift = (event.Key.Mods & xgKeyModShift) != 0 || key == xgKey::LeftShift || key == xgKey::RightShift;
                _control = (event.Key.Mods & xgKeyModCtrl) != 0 || key == xgKey::LeftCtrl || key == xgKey::RightCtrl;
                SetDevice(UIDevice::Keyboard);
                if (!active)
                    break;
                Document* focus = FocusDocument(false);
                if (focus && focus->Typing())
                {
                    std::string copied;
                    if (focus->Edit(static_cast<uint32_t>(key), _shift, _control, &copied, window ? window->GetClipboardText() : nullptr))
                    {
                        if (!copied.empty() && window)
                            window->SetClipboardText(copied.c_str());
                        takeKey(key);
                        break;
                    }
                    if (key == xgKey::Space)
                        break;
                }
                const UICommand command = CommandOf(key, _shift);
                if (command != UICommand::None && (!event.Key.Repeat || Repeats(command) || command == UICommand::Next || command == UICommand::Previous) && Send(command))
                    takeKey(key);
                break;
            }
            case xgEventType::KeyUp:
                if (event.Key.Code == xgKey::LeftShift || event.Key.Code == xgKey::RightShift)
                    _shift = false;
                if (event.Key.Code == xgKey::LeftCtrl || event.Key.Code == xgKey::RightCtrl)
                    _control = false;
                break;
            case xgEventType::TextInput:
                if (!active || _control)
                    break;
                if (Document* focus = FocusDocument(false); focus && focus->Typing())
                    focus->Type(std::string_view(event.TextInput.Text, strnlen(event.TextInput.Text, sizeof(event.TextInput.Text))));
                break;
            case xgEventType::GamepadButtonDown:
            {
                SetDevice(UIDevice::Gamepad);
                const auto button = static_cast<GamepadButton>(event.GamepadButton.Button);
                const UICommand command = CommandOf(button);
                if (active && command != UICommand::None && Send(command))
                {
                    consume.GamepadButtons |= 1u << static_cast<uint32_t>(button);
                    if (Repeats(command))
                    {
                        _held = command;
                        _heldByStick = false;
                        _repeat = FirstRepeat;
                    }
                }
                break;
            }
            case xgEventType::GamepadButtonUp:
                if (!_heldByStick && CommandOf(static_cast<GamepadButton>(event.GamepadButton.Button)) == _held)
                    _held = UICommand::None;
                break;
            case xgEventType::GamepadAxisMotion:
                if (event.GamepadAxis.Axis == 0 || event.GamepadAxis.Axis == 1)
                {
                    const float value = event.GamepadAxis.Value / 32767.0f;
                    _stick[event.GamepadAxis.Axis] = value;
                    if (std::abs(value) > StickOn)
                        SetDevice(UIDevice::Gamepad);
                }
                break;
            default:
                break;
            }
        }
        point(wheel[0], wheel[1]);
        _takenButtons &= _mouseButtons;

        const float strong = (std::max)(std::abs(_stick[0]), std::abs(_stick[1]));
        if (active && !_heldByStick && _held == UICommand::None && strong > StickOn)
        {
            const UICommand command = std::abs(_stick[0]) > std::abs(_stick[1]) ? (_stick[0] > 0.0f ? UICommand::Right : UICommand::Left)
                : (_stick[1] > 0.0f ? UICommand::Down : UICommand::Up);
            if (Send(command))
            {
                _held = command;
                _heldByStick = true;
                _repeat = FirstRepeat;
            }
        }
        if (_heldByStick && strong < StickOff)
        {
            _held = UICommand::None;
            _heldByStick = false;
        }
        if (_held != UICommand::None)
        {
            _repeat -= dt;
            if (!active || !FocusDocument(false))
                _held = UICommand::None;
            else if (_repeat <= 0.0f)
            {
                _repeat += NextRepeat;
                Send(_held);
            }
        }

        Document* focus = active ? FocusDocument(false) : nullptr;
        if (focus && focus->Has(UIDocumentFlags::Modal) && !focus->OnSurface() && !focus->Focus() && _device == UIDevice::Gamepad)
            focus->FocusFirst();
        for (Document* document : InputDocuments(true))
            document->SetFocusVisible(document == focus && _device != UIDevice::Mouse);
        const bool typing = focus && focus->Typing();
        if (typing != _typing)
        {
            _typing = typing;
            if (window && typing)
                window->StartTextInput();
            else if (window)
                window->StopTextInput();
        }
        if (!input || !active)
            return;
        consume.Size = sizeof(InputConsume);
        consume.MouseButtons = _takenButtons;
        if (focus && focus->Has(UIDocumentFlags::Modal) && !focus->OnSurface())
            consume.Flags = InputConsumeFlags::AllKeys | InputConsumeFlags::AllGamepads | InputConsumeFlags::Mouse | (typing ? InputConsumeFlags::None : InputConsumeFlags::Below);
        else
        {
            if (typing)
                consume.Flags |= InputConsumeFlags::AllKeys;
            if (_heldByStick)
                consume.Flags |= InputConsumeFlags::LeftStick;
            if (_pointerOver && (wheel[0] != 0.0f || wheel[1] != 0.0f))
                consume.Flags |= InputConsumeFlags::Wheel;
        }
        input->Consume(&consume);
    }

    ImageRef UISystemImpl::FindImage(const std::string& asset)
    {
        if (asset.empty() || !_resources || !_renderer)
            return {};
        const auto found = _images.find(asset);
        if (found != _images.end())
            return found->second.Ref;
        Image& image = _images[asset];
        ResourceID id = {};
        if (ParseResourceID(asset.substr(0, asset.find('/')).c_str(), &id))
            image.Handle = _resources->Acquire(_moduleId, _resources->FindType(TextureResourceType), &id);
        _imagesVersion = 0;
        if (image.Handle && _resources->GetState(image.Handle) == ResourceState::Ready)
        {
            const auto* info = static_cast<const TextureResourceInfo*>(_resources->GetData(image.Handle));
            image.Ref = { image.Handle, info->TextureId, static_cast<float>(info->Width), static_cast<float>(info->Height) };
            image.Ready = true;
        }
        return image.Ref;
    }

    void UISystemImpl::PollImages()
    {
        if (!_resources || _images.empty())
            return;
        if (++_imageSweep >= 600)
        {
            _imageSweep = 0;
            std::vector<std::string> unused;
            for (const auto& image : _images)
                if (std::none_of(_documents.begin(), _documents.end(), [&](const auto& document) { return document->SurfaceTexture == image.first || document->Uses(image.first); }))
                    unused.push_back(image.first);
            for (const std::string& name : unused)
            {
                if (_images[name].Handle)
                    _resources->Release(_moduleId, _images[name].Handle);
                _images.erase(name);
            }
        }
        const uint64_t version = _resources->GetChangeVersion();
        if (version == _imagesVersion)
            return;
        _imagesVersion = version;
        bool changed = false;
        for (auto& [name, image] : _images)
        {
            if (image.Handle && _resources->IsStale(image.Handle))
            {
                _resources->Release(_moduleId, image.Handle);
                image = {};
            }
            if (!image.Handle)
            {
                ResourceID id = {};
                if (ParseResourceID(name.substr(0, name.find('/')).c_str(), &id))
                    image.Handle = _resources->Acquire(_moduleId, _resources->FindType(TextureResourceType), &id);
                changed = true;
            }
            if (!image.Ready && image.Handle && _resources->GetState(image.Handle) == ResourceState::Ready)
            {
                const auto* info = static_cast<const TextureResourceInfo*>(_resources->GetData(image.Handle));
                image.Ref = { image.Handle, info->TextureId, static_cast<float>(info->Width), static_cast<float>(info->Height) };
                image.Ready = true;
                changed = true;
            }
        }
        if (changed)
            for (const auto& document : _documents)
                document->ImageChanged();
    }

    void UISystemImpl::ReleaseImages()
    {
        if (_resources)
            for (auto& image : _images)
                if (image.second.Handle)
                    _resources->Release(_moduleId, image.second.Handle);
        _images.clear();
        _imagesVersion = 0;
        for (const auto& document : _documents)
            document->ImageChanged();
    }

    UISystemImpl::View& UISystemImpl::ViewOf(uint64_t id)
    {
        for (const auto& view : _views)
            if (view->Id == id)
                return *view;
        _views.push_back(std::make_unique<View>());
        _views.back()->Id = id;
        _views.back()->Changed = true;
        return *_views.back();
    }

    void UISystemImpl::SubmitTo(Renderer& renderer, const View& view, uint64_t id, float width, float height)
    {
        UIRenderList list = ListOf(view.Target);
        const float fit = (std::min)(width / view.Width, height / view.Height);
        const float x = 2.0f * fit / width;
        const float y = 2.0f * fit / height;
        list.ToClip[0] = x;
        list.ToClip[5] = -y;
        list.ToClip[10] = 1.0f;
        list.ToClip[15] = 1.0f;
        list.ToClip[12] = -x * view.Width * 0.5f;
        list.ToClip[13] = y * view.Height * 0.5f;
        renderer.SetRenderViewUI(id, &list);
    }

    void UISystemImpl::Update(Renderer* renderer, float dt, float gameDt)
    {
        if (renderer != _renderer)
        {
            if (_renderer)
                ReleaseImages();
            _renderer = renderer;
            _text.SetRenderer(renderer);
            _views.clear();
            _sent.clear();
            _placed.clear();
            _sentTextures.clear();
        }
        PollImages();

        std::vector<RenderViewSize> sizes;
        if (renderer)
        {
            sizes.resize(renderer->GetRenderViews(nullptr, 0));
            if (!sizes.empty())
                renderer->GetRenderViews(sizes.data(), static_cast<uint32_t>(sizes.size()));
        }
        const auto isGame = [](const RenderViewSize& view) { return (view.Flags & static_cast<uint32_t>(RenderViewFlags::UseMainCamera)) != 0; };
        const auto sizeOf = [&](uint64_t id) -> const RenderViewSize*
        {
            for (const RenderViewSize& size : sizes)
                if (size.Id == id)
                    return &size;
            return nullptr;
        };
        const RenderViewSize* primary = _rects.empty() ? nullptr : sizeOf(_rects.front().View);
        for (size_t i = 0; i < sizes.size() && !primary; ++i)
            if (isGame(sizes[i]))
                primary = &sizes[i];
        _primary = primary ? primary->Id : 0;
        if (primary)
        {
            _primarySize[0] = static_cast<float>(primary->Width);
            _primarySize[1] = static_cast<float>(primary->Height);
        }
        else
        {
            _primarySize[0] = _rects.empty() ? 0.0f : _rects.front().Width;
            _primarySize[1] = _rects.empty() ? 0.0f : _rects.front().Height;
        }

        const Clock::time_point layoutStart = Clock::now();
        std::vector<Document*> documents = Sorted();
        std::reverse(documents.begin(), documents.end());
        std::vector<uint64_t> used = { 0 };
        for (Document* document : documents)
        {
            const uint64_t id = TargetOf(*document);
            if (std::find(used.begin(), used.end(), id) == used.end())
                used.push_back(id);
            const RenderViewSize* size = id != 0 ? sizeOf(id) : nullptr;
            float width = id == 0 ? _primarySize[0] : size ? static_cast<float>(size->Width) : 0.0f;
            float height = id == 0 ? _primarySize[1] : size ? static_cast<float>(size->Height) : 0.0f;
            if (document->Has(UIDocumentFlags::World))
            {
                width = document->Surface.Width * document->Surface.PixelsPerMetre;
                height = document->Surface.Height * document->Surface.PixelsPerMetre;
            }
            else if ((id & TextureTarget) != 0)
            {
                const ImageRef image = FindImage(document->SurfaceTexture);
                width = image.Width;
                height = image.Height;
            }
            if (width <= 0.0f || height <= 0.0f || !document->Shown())
                continue;
            View& view = ViewOf(id);
            view.Width = width;
            view.Height = height;
            constexpr float NoInsets[4] = {};
            document->Resize(width, height, _reference, id == 0 ? _userScale : 1.0f, id == 0 ? _safe : NoInsets);
            document->Advance(document->Has(UIDocumentFlags::GameTime) ? gameDt : dt);
            document->Refresh();
            view.Changed |= document->NeedsDraw();
        }
        _layoutMs = Milliseconds(layoutStart);

        const Clock::time_point drawStart = Clock::now();
        for (int pass = 0; pass < 2; ++pass)
        {
            const bool everything = _order || _atlasVersion != _text.AtlasVersion();
            _atlasVersion = _text.AtlasVersion();
            _order = false;
            for (const auto& view : _views)
            {
                if (!view->Changed && !everything)
                    continue;
                view->Changed = false;
                view->Drawn = true;
                view->Target.Clear();
                for (Document* document : documents)
                    if (TargetOf(*document) == view->Id && document->Shown() && document->Width() > 0.0f)
                        document->Draw(view->Target);
            }
            _text.Upload();
            if (_atlasVersion == _text.AtlasVersion())
                break;
        }
        _drawMs = Milliseconds(drawStart);

        std::erase_if(_views, [&](const auto& view) { return view->Id != 0 && std::find(used.begin(), used.end(), view->Id) == used.end(); });
        if (!renderer)
            return;
        std::vector<Sent> sent;
        for (const RenderViewSize& size : sizes)
        {
            const View* source = nullptr;
            for (const auto& view : _views)
                if (view->Id == size.Id || (view->Id == 0 && !source && isGame(size)))
                    source = view.get();
            const auto before = std::find_if(_sent.begin(), _sent.end(), [&](const Sent& entry) { return entry.Id == size.Id; });
            const bool had = before != _sent.end();
            if (!source || source->Target.Primitives.empty() || size.Width <= 0 || size.Height <= 0)
            {
                if (had)
                    renderer->SetRenderViewUI(size.Id, nullptr);
                continue;
            }
            if (source->Drawn || !had || before->Width != size.Width || before->Height != size.Height)
                SubmitTo(*renderer, *source, size.Id, static_cast<float>(size.Width), static_cast<float>(size.Height));
            sent.push_back({ size.Id, size.Width, size.Height });
        }
        _sent = std::move(sent);
        SendSurfaces(*renderer);
        for (const auto& view : _views)
            view->Drawn = false;
    }

    void UISystemImpl::DetachRenderer()
    {
        ReleaseImages();
        _text.DropRenderer(true);
        if (_renderer)
            for (const Placed& placed : _placed)
                _renderer->SetUISurface(placed.Document, nullptr, nullptr);
        _placed.clear();
        _sentTextures.clear();
        _renderer = nullptr;
        _views.clear();
        _sent.clear();
        _order = true;
    }

    void UISystemImpl::InvalidateAsset(const ResourceGUID* asset)
    {
        if (asset)
            _text.Invalidate(*asset);
    }

    Subsystem* NewUISystem(ResourceSystem* resources, uint32_t moduleId)
    {
        return new UISystemImpl(resources, moduleId);
    }
}
