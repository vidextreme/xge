// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cstdint>
#include "xgBase.h"
#include "xgEvent.h"
#include "xgSubsystem.h"

namespace xg
{
    // Gamepad buttons, in SDL's order (the platform layer passes SDL_GamepadButton values through).
    XG_ENUM()
    enum class GamepadButton : uint8_t
    {
        South = 0,
        East,
        West,
        North,
        Back,
        Guide,
        Start,
        LeftStick,
        RightStick,
        LeftShoulder,
        RightShoulder,
        DpadUp,
        DpadDown,
        DpadLeft,
        DpadRight,
        Misc1,
        RightPaddle1,
        LeftPaddle1,
        RightPaddle2,
        LeftPaddle2,
        Touchpad,
        Count,
    };

    // Gamepad axes, in SDL's order. Sticks are -1..1 (Y down is positive, as SDL reports it), triggers 0..1.
    XG_ENUM()
    enum class GamepadAxis : uint8_t
    {
        LeftX = 0,
        LeftY,
        RightX,
        RightY,
        LeftTrigger,
        RightTrigger,
        Count,
    };

    XG_ENUM(flags)
    enum class InputStateFlags : uint32_t
    {
        None = 0,
        // Game input is blocked this frame (the editor has focus outside the Game view); the state still holds the
        // devices, so editor previews read it.
        GameBlocked = 1u << 0,
        // The main window has focus.
        WindowFocused = 1u << 1,
    };

    constexpr int InputMaxGamepads = 4;
    constexpr int InputKeyWords = 8;

    struct InputGamepadState
    {
        // SDL joystick instance id, 0 when the slot is empty.
        int32_t DeviceId;
        uint32_t Buttons;
        uint32_t PreviousButtons;
        float Axes[static_cast<int>(GamepadAxis::Count)];
    };

    // The devices as of this frame, rebuilt after the window's events are polled. Key bits are indexed by xgKey,
    // mouse bits by xgMouseButton. Previous* hold last frame's bits, so pressed = now and not before.
    struct InputState
    {
        uint32_t Size;
        uint32_t Flags;
        uint64_t Frame;
        uint32_t Keys[InputKeyWords];
        uint32_t PreviousKeys[InputKeyWords];
        float MouseX;
        float MouseY;
        float MouseDeltaX;
        float MouseDeltaY;
        float WheelX;
        float WheelY;
        uint32_t MouseButtons;
        uint32_t PreviousMouseButtons;
        int32_t GamepadCount;
        uint32_t Reserved;
        InputGamepadState Gamepads[InputMaxGamepads];
    };

    // Root subsystem that folds each frame's main window events into an InputState.
    class InputSystem : public Subsystem
    {
        XG_DECLARE_BASE_SUBSYSTEM(InputSystem)
    public:
        virtual ~InputSystem() = default;

        virtual void Update(const xgEvent* events, int count) = 0;
        virtual const InputState* GetState() const = 0;
        virtual void SetGameBlocked(bool blocked) = 0;
        virtual bool IsGameBlocked() const = 0;
    };
}
