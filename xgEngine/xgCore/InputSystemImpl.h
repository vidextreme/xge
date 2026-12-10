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

    private:
        int SlotOf(int deviceId, bool add);
        void ReleaseAll();

        InputState _state = {};
        bool _blocked = false;
        bool _hasMouse = false;
    };
}
