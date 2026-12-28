// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "InputSystemImpl.h"
#include "xgLog.h"
#include <cstring>

namespace xg
{
    namespace
    {
        void SetBit(uint32_t* words, int count, int index, bool on)
        {
            if (index < 0 || index >= count * 32)
                return;
            const uint32_t mask = 1u << (index & 31);
            if (on)
                words[index >> 5] |= mask;
            else
                words[index >> 5] &= ~mask;
        }

        float NormalizeAxis(int axis, float raw)
        {
            float value = raw / 32767.0f;
            if (value < -1.0f)
                value = -1.0f;
            if (value > 1.0f)
                value = 1.0f;
            if (axis >= static_cast<int>(GamepadAxis::LeftTrigger) && value < 0.0f)
                value = 0.0f;
            return value;
        }
    }

    InputSystemImpl::InputSystemImpl()
    {
        _state.Size = sizeof(InputState);
    }

    int InputSystemImpl::SlotOf(int deviceId, bool add)
    {
        if (deviceId == 0)
            return -1;
        for (int i = 0; i < InputMaxGamepads; ++i)
            if (_state.Gamepads[i].DeviceId == deviceId)
                return i;
        if (!add)
            return -1;
        for (int i = 0; i < InputMaxGamepads; ++i)
        {
            if (_state.Gamepads[i].DeviceId == 0)
            {
                _state.Gamepads[i] = {};
                _state.Gamepads[i].DeviceId = deviceId;
                _padButtons[i] = 0;
                _hiddenPadButtons[i] = 0;
                std::memset(_axes[i], 0, sizeof(_axes[i]));
                return i;
            }
        }
        return -1;
    }

    void InputSystemImpl::ReleaseAll()
    {
        std::memset(_keys, 0, sizeof(_keys));
        _mouseButtons = 0;
    }

    void InputSystemImpl::Update(const xgEvent* events, int count)
    {
        ++_state.Frame;
        std::memcpy(_state.PreviousKeys, _state.Keys, sizeof(_state.Keys));
        _state.PreviousMouseButtons = _state.MouseButtons;
        for (InputGamepadState& pad : _state.Gamepads)
            pad.PreviousButtons = pad.Buttons;
        _state.MouseDeltaX = 0.0f;
        _state.MouseDeltaY = 0.0f;
        _state.WheelX = 0.0f;
        _state.WheelY = 0.0f;

        for (int i = 0; i < count; ++i)
        {
            const xgEvent& e = events[i];
            switch (e.Type)
            {
            case xgEventType::KeyDown:
            case xgEventType::KeyUp:
                SetBit(_keys, InputKeyWords, static_cast<int>(e.Key.Code), e.Type == xgEventType::KeyDown);
                break;
            case xgEventType::MouseMove:
            {
                if (e.MouseMove.Relative)
                {
                    _state.MouseDeltaX += e.MouseMove.DeltaX;
                    _state.MouseDeltaY += e.MouseMove.DeltaY;
                    _hasMouse = false;
                    break;
                }
                const float x = static_cast<float>(e.MouseMove.X);
                const float y = static_cast<float>(e.MouseMove.Y);
                if (_hasMouse)
                {
                    _state.MouseDeltaX += x - _state.MouseX;
                    _state.MouseDeltaY += y - _state.MouseY;
                }
                _state.MouseX = x;
                _state.MouseY = y;
                _hasMouse = true;
                break;
            }
            case xgEventType::MouseButtonDown:
            case xgEventType::MouseButtonUp:
                SetBit(&_mouseButtons, 1, static_cast<int>(e.MouseButton.Button), e.Type == xgEventType::MouseButtonDown);
                break;
            case xgEventType::MouseWheel:
                _state.WheelX += e.MouseWheel.X;
                _state.WheelY += e.MouseWheel.Y;
                break;
            case xgEventType::MouseLeave:
                _hasMouse = false;
                break;
            case xgEventType::WindowFocusLost:
                ReleaseAll();
                _state.Flags &= ~static_cast<uint32_t>(InputStateFlags::WindowFocused);
                break;
            case xgEventType::WindowFocusGained:
                _state.Flags |= static_cast<uint32_t>(InputStateFlags::WindowFocused);
                break;
            case xgEventType::GamepadConnected:
                if (SlotOf(e.GamepadConnection.DeviceId, true) >= 0)
                    xg::Log(xg::MessageType::Info, "[Input] Gamepad %d connected", e.GamepadConnection.DeviceId);
                break;
            case xgEventType::GamepadDisconnected:
            {
                const int slot = SlotOf(e.GamepadConnection.DeviceId, false);
                if (slot >= 0)
                {
                    _state.Gamepads[slot] = {};
                    _padButtons[slot] = 0;
                    xg::Log(xg::MessageType::Info, "[Input] Gamepad %d disconnected", e.GamepadConnection.DeviceId);
                }
                break;
            }
            case xgEventType::GamepadButtonDown:
            case xgEventType::GamepadButtonUp:
            {
                const int slot = SlotOf(e.GamepadButton.DeviceId, true);
                if (slot >= 0)
                    SetBit(&_padButtons[slot], 1, e.GamepadButton.Button, e.Type == xgEventType::GamepadButtonDown);
                break;
            }
            case xgEventType::GamepadAxisMotion:
            {
                const int slot = SlotOf(e.GamepadAxis.DeviceId, true);
                if (slot >= 0 && e.GamepadAxis.Axis >= 0 && e.GamepadAxis.Axis < static_cast<int>(GamepadAxis::Count))
                    _axes[slot][e.GamepadAxis.Axis] = NormalizeAxis(e.GamepadAxis.Axis, e.GamepadAxis.Value);
                break;
            }
            default:
                break;
            }
        }

        for (int i = 0; i < InputKeyWords; ++i)
        {
            _hiddenKeys[i] &= _keys[i];
            _state.Keys[i] = _keys[i] & ~_hiddenKeys[i];
        }
        _hiddenMouseButtons &= _mouseButtons;
        _state.MouseButtons = _mouseButtons & ~_hiddenMouseButtons;
        for (int i = 0; i < InputMaxGamepads; ++i)
        {
            if (_state.Gamepads[i].DeviceId == 0)
                continue;
            _hiddenPadButtons[i] &= _padButtons[i];
            _state.Gamepads[i].Buttons = _padButtons[i] & ~_hiddenPadButtons[i];
            std::memcpy(_state.Gamepads[i].Axes, _axes[i], sizeof(_axes[i]));
        }

        int pads = 0;
        for (const InputGamepadState& pad : _state.Gamepads)
            if (pad.DeviceId != 0)
                ++pads;
        _state.GamepadCount = pads;
        if (_blocked)
            _state.Flags |= static_cast<uint32_t>(InputStateFlags::GameBlocked);
        else
            _state.Flags &= ~static_cast<uint32_t>(InputStateFlags::GameBlocked);

        const InputState last = _topState;
        _topState = _state;
        std::memcpy(_topState.PreviousKeys, last.Keys, sizeof(last.Keys));
        _topState.PreviousMouseButtons = last.MouseButtons;
        for (int i = 0; i < InputMaxGamepads; ++i)
            if (_topState.Gamepads[i].DeviceId == last.Gamepads[i].DeviceId)
                _topState.Gamepads[i].PreviousButtons = last.Gamepads[i].Buttons;
    }

    void InputSystemImpl::SetTopState(bool all)
    {
        std::memcpy(_topState.Keys, all ? _keys : _state.Keys, sizeof(_topState.Keys));
        _topState.MouseButtons = all ? _mouseButtons : _state.MouseButtons;
        for (int i = 0; i < InputMaxGamepads; ++i)
            _topState.Gamepads[i].Buttons = all ? _padButtons[i] : _state.Gamepads[i].Buttons;
        if (all)
            return;
        std::memcpy(&_topState.MouseDeltaX, &_state.MouseDeltaX, sizeof(float) * 4);
        for (int i = 0; i < InputMaxGamepads; ++i)
            std::memcpy(_topState.Gamepads[i].Axes, _state.Gamepads[i].Axes, sizeof(_state.Gamepads[i].Axes));
    }

    void InputSystemImpl::Consume(const InputConsume* consume)
    {
        if (!consume || consume->Size < sizeof(InputConsume))
            return;
        const auto has = [consume](InputConsumeFlags flag) { return (static_cast<uint32_t>(consume->Flags) & static_cast<uint32_t>(flag)) != 0; };
        for (int i = 0; i < InputKeyWords; ++i)
        {
            _hiddenKeys[i] |= (has(InputConsumeFlags::AllKeys) ? 0xFFFFFFFFu : consume->Keys[i]) & _keys[i];
            _state.Keys[i] &= ~_hiddenKeys[i];
        }
        _hiddenMouseButtons |= (has(InputConsumeFlags::Mouse) ? 0xFFFFFFFFu : consume->MouseButtons) & _mouseButtons;
        _state.MouseButtons &= ~_hiddenMouseButtons;
        if (has(InputConsumeFlags::Mouse))
        {
            _state.MouseDeltaX = 0.0f;
            _state.MouseDeltaY = 0.0f;
        }
        if (has(InputConsumeFlags::Mouse) || has(InputConsumeFlags::Wheel))
        {
            _state.WheelX = 0.0f;
            _state.WheelY = 0.0f;
        }
        for (int i = 0; i < InputMaxGamepads; ++i)
        {
            InputGamepadState& pad = _state.Gamepads[i];
            _hiddenPadButtons[i] |= (has(InputConsumeFlags::AllGamepads) ? 0xFFFFFFFFu : consume->GamepadButtons) & _padButtons[i];
            pad.Buttons &= ~_hiddenPadButtons[i];
            if (has(InputConsumeFlags::AllGamepads))
                std::memset(pad.Axes, 0, sizeof(pad.Axes));
            else if (has(InputConsumeFlags::LeftStick))
            {
                pad.Axes[static_cast<int>(GamepadAxis::LeftX)] = 0.0f;
                pad.Axes[static_cast<int>(GamepadAxis::LeftY)] = 0.0f;
            }
        }
        SetTopState(has(InputConsumeFlags::Below));
    }
}
