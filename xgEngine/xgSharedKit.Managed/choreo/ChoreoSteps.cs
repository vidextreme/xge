// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

namespace xg
{
    [Step("Wait", Category = "General", Icon = "Clock", Preview = true, Tooltip = "Waits a number of seconds")]
    public sealed class WaitStep : Step
    {
        [Tooltip("How long to wait")]
        public float Seconds = 1.0f;

        protected override void OnStart(SlotRef slot)
        {
            if (Seconds <= 0.0f)
                End();
        }

        protected override void OnUpdate(float deltaTime)
        {
            if (ElapsedTime >= Seconds)
                End(ElapsedTime - Math.Max(Seconds, 0.0f));
        }
    }

    [Step("Event Broadcast", Category = "General", Icon = "Info", Tooltip = "Tells the game's code: calls everything subscribed to the key with EventX<string>")]
    public sealed class EventBroadcastStep : Step
    {
        [Tooltip("The key that code subscribes to with EventX<string>.Subscribe")]
        public string Key = string.Empty;

        protected override void OnStart(SlotRef slot)
        {
            if (Key.Length > 0)
                XFG.Core.EventX<string>.Broadcast(Key);
            End();
        }
    }
}
