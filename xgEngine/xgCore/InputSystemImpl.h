// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include "xgInput.h"

namespace xg
{
    class InputSystemImpl : public InputSystem
    {
        XG_DECLARE_SUBSYSTEM(InputSystemImpl, InputSystem)
    public:
        InputSystemImpl();

        void Update(const xgEvent* events, int count) override;
        const InputState* GetState() const override { return &_state; }
        void SetGameBlocked(bool blocked) override { _blocked = blocked; }
        bool IsGameBlocked() const override { return _blocked; }
        void Consume(const InputConsume* consume) override;
        const InputState* GetTopState() const override { return &_topState; }

    private:
        int SlotOf(int deviceId, bool add);
        void ReleaseAll();
        void SetTopState(bool all);

        InputState _state = {};
        InputState _topState = {};
        // The devices as they are, and what of them is held back until it is released.
        uint32_t _keys[InputKeyWords] = {};
        uint32_t _hiddenKeys[InputKeyWords] = {};
        uint32_t _mouseButtons = 0;
        uint32_t _hiddenMouseButtons = 0;
        uint32_t _padButtons[InputMaxGamepads] = {};
        uint32_t _hiddenPadButtons[InputMaxGamepads] = {};
        float _axes[InputMaxGamepads][static_cast<int>(GamepadAxis::Count)] = {};
        bool _blocked = false;
        bool _hasMouse = false;
    };
}
