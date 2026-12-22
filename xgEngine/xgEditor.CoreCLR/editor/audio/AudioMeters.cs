// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // The buses' levels as the meters show them. Reading the engine's peaks clears them, so the panels share one read a
    // frame.
    internal static class AudioMeters
    {
        public sealed class Meter
        {
            public float Left;
            public float Right;
            public float Hold;
            public float HoldLeft;
            public float HoldRight;
            public int Voices;
        }

        private static readonly Dictionary<string, Meter> _meters = new(StringComparer.Ordinal);
        private static int _frame = -1;
        private static long _last;

        public static Meter Of(string bus)
        {
            if (!_meters.TryGetValue(bus, out Meter? meter))
                _meters[bus] = meter = new Meter();
            return meter;
        }

        public static void Update()
        {
            if (_frame == DragPayload.Frame)
                return;
            _frame = DragPayload.Frame;
            long now = Environment.TickCount64;
            float seconds = Math.Clamp((now - _last) / 1000.0f, 0.0f, 0.25f);
            _last = now;
            float fall = MathF.Pow(0.02f, seconds);
            float holdFall = MathF.Pow(0.45f, seconds);
            Span<AudioBusStatus> status = stackalloc AudioBusStatus[64];
            IReadOnlyList<string> applied = AudioMixerDriver.Shared.Applied;
            int count = Math.Min(Math.Min(AudioMixer.GetStatus(status), status.Length), applied.Count);
            for (int i = 0; i < count; i++)
            {
                Meter meter = Of(applied[i]);
                meter.Left = MathF.Max(status[i].PeakLeft, meter.Left * fall);
                meter.Right = MathF.Max(status[i].PeakRight, meter.Right * fall);
                meter.HoldLeft = MathF.Max(meter.Left, meter.HoldLeft * holdFall);
                meter.HoldRight = MathF.Max(meter.Right, meter.HoldRight * holdFall);
                meter.Hold = MathF.Max(meter.HoldLeft, meter.HoldRight);
                meter.Voices = status[i].Voices;
            }
        }
    }
}
