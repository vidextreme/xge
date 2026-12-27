// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <algorithm>
#include <cmath>
#include <cstdint>
#include "xgBase.h"

namespace xg
{
    // The engine's clock, filled at the start of each frame. Game time runs Scale times as fast as real time and stands
    // still while the actor updates are paused.
    XG_SERIALIZABLE(managed)
    struct TimeState
    {
        // Seconds of game time and of real time since the start.
        double Elapsed;
        double UnscaledElapsed;
        uint64_t FrameCount;
        float Scale;
        // Seconds of game time and of real time this frame took.
        float DeltaTime;
        float UnscaledDeltaTime;
        // How far the frame is between the last two fixed steps, 0 to 1.
        float FixedAlpha;
    };
    static_assert(sizeof(TimeState) == 40, "TimeState must stay 40 bytes");

    inline constexpr float MaxTimeScale = 100.0f;

    // Begins a frame that took dt seconds. scale is the one asked for since the last frame.
    inline void AdvanceTime(TimeState& time, float dt, float scale, bool paused, bool step, float stepDt)
    {
        time.Scale = scale;
        time.UnscaledDeltaTime = dt;
        time.DeltaTime = paused ? (step ? stepDt : 0.0f) : dt * scale;
        time.UnscaledElapsed += time.UnscaledDeltaTime;
        time.Elapsed += time.DeltaTime;
        ++time.FrameCount;
    }

    // How many fixed steps gameDt brings; accumulator keeps the rest. Fast game time may take more steps in a frame.
    inline int TakeFixedSteps(float& accumulator, float gameDt, float fixedDt, int maxSteps, float scale)
    {
        const int most = maxSteps * static_cast<int>(std::ceil((std::max)(scale, 1.0f)));
        accumulator += gameDt;
        const int steps = (std::min)(static_cast<int>(accumulator / fixedDt), most);
        accumulator = (std::min)(accumulator - static_cast<float>(steps) * fixedDt, fixedDt);
        return steps;
    }

    // The clock by name: Time(engine).DeltaTime(). Clock is a ScriptEngine.
    template<typename Clock>
    class Time
    {
    public:
        explicit Time(Clock* engine) : _engine(engine) {}

        float Scale() const { return _engine->GetTime()->Scale; }
        // From the next frame on; 0 stops the game, 1 is normal.
        void SetScale(float scale) const { _engine->SetTimeScale(scale); }
        float DeltaTime() const { return _engine->GetTime()->DeltaTime; }
        float UnscaledDeltaTime() const { return _engine->GetTime()->UnscaledDeltaTime; }
        double Elapsed() const { return _engine->GetTime()->Elapsed; }
        double UnscaledElapsed() const { return _engine->GetTime()->UnscaledElapsed; }
        uint64_t FrameCount() const { return _engine->GetTime()->FrameCount; }

    private:
        Clock* _engine;
    };
}
