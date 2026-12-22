// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text;
using xg;
using xg.editor;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Test hook XG_AUDIO_TEST=play:<seconds>: once the open scene has an Audio Source, plays it for that long, logs what is
    // heard at the listener once a second ([AudioPlay] lines) and stops.
    internal static class AudioPlaySmoke
    {
        private const int StartFrame = 150;

        private static readonly AudioVoiceInfo[] _voices = new AudioVoiceInfo[32];
        private static int _frames;
        private static long _started;
        private static int _second;
        private static bool _done;

        public static void Update(string mode)
        {
            if (_done || ++_frames < StartFrame || !int.TryParse(mode, out int seconds))
                return;
            if (_started == 0)
            {
                _started = Environment.TickCount64;
                PlayMode.Play();
                return;
            }
            if (Environment.TickCount64 - _started < (_second + 1) * 1000L)
                return;
            _second++;
            StringBuilder text = new();
            AudioStats stats = Audio.Stats;
            text.Append(FormattableString.Invariant($"[AudioPlay] {_second} s: reverb {stats.ReverbWet:0.00} for {stats.ReverbDecay:0.0} s, {stats.Rays} rays, audio thread {stats.BackendLoad * 100.0f:0.0}%"));
            int count = Math.Min(AudioMixer.GetVoices(_voices), _voices.Length);
            for (int i = 0; i < count; ++i)
            {
                AudioVoiceInfo voice = _voices[i];
                text.Append(FormattableString.Invariant($"; {AudioMixerPanel.EventName(voice.Event)} {voice.Distance:0.0} m gain {voice.DirectGain:0.00} low-pass {voice.LowPassHz:0} Hz portal {voice.PortalShare:0.00}"));
            }
            Debug.Log(text.ToString());
            if (_second < seconds)
                return;
            _done = true;
            PlayMode.Stop();
            Debug.Log("[AudioPlay] done");
        }
    }
}
