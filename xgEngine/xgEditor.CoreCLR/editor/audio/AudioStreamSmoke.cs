// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // Test hook XG_AUDIO_TEST=stream:<long clip>,<short clip> (audio clips under Assets, with an AudioModule): sets both to
    // Load Type Streamed, waits for their builds, plays the long one for 4 s with a 600 ms stall of the main thread after
    // 1 s, and the short one looping for 2 s, then logs [AudioStream] lines (buffered bytes against the clip's size,
    // refills, bytes read, underruns). Rewrites the clips' metas, so use a scratch project.
    internal static class AudioStreamSmoke
    {
        private static int _frame;
        private static int _stage;
        private static AudioPlay _long, _loop;
        private static System.Diagnostics.Stopwatch? _clock;
        private static bool _stalled;

        private static bool Streamed(AssetDatabase assets, string path) => assets.ImportTagsOf(path).Contains("@load:streamed");

        public static void Update(string clipList)
        {
            _frame++;
            if (ProjectService.Assets is not { } assets || _frame < 60)
                return;
            string[] clips = clipList.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (clips.Length != 2)
                return;
            switch (_stage)
            {
                case 0:
                    if (clips.Any(c => assets.GuidOf(c) is null))
                        return;
                    foreach (string clip in clips.Where(c => !Streamed(assets, c)))
                    {
                        AssetMeta meta = AssetMetaStore.Read(assets.FullPath(clip));
                        var import = meta.ImportSettings;
                        (AudioImportSettings.From(import) with { LoadType = AudioLoadType.Streamed }).WriteTo(import);
                        assets.SetImportSettings(clip, import);
                    }
                    Debug.Log("[AudioStream] set Load Type Streamed");
                    _stage = 1;
                    break;
                case 1:
                {
                    if (!clips.All(c => Streamed(assets, c)))
                        return;
                    string longGuid = assets.GuidOf(clips[0])!;
                    _long = Audio.Play(AudioEvent.FromText(longGuid));
                    AudioPlayOptions loop = AudioPlayOptions.Default;
                    loop.Loop = true;
                    _loop = Audio.Play(AudioEvent.FromText(assets.GuidOf(clips[1])!), loop);
                    long clipBytes = new FileInfo(Path.Combine(ProjectService.Current!.Root, "Library", "Data", "Audio", longGuid + ".xdu")).Length;
                    AudioStreamStats s = Audio.StreamStats;
                    Debug.Log($"[AudioStream] playing {_long.IsValid}/{_loop.IsValid}: {s.Streams} streams, buffers {s.BufferedBytes} bytes for a {clipBytes}-byte clip, read {s.BytesRead}");
                    _clock = System.Diagnostics.Stopwatch.StartNew();
                    _stage = 2;
                    break;
                }
                case 2:
                {
                    double t = _clock!.Elapsed.TotalSeconds;
                    if (!_stalled && t >= 1.0)
                    {
                        _stalled = true;
                        Thread.Sleep(600);
                        Debug.Log($"[AudioStream] stalled the main thread for 600 ms at {t:0.00} s");
                    }
                    if (_loop.IsValid && t >= 2.0)
                    {
                        AudioStreamStats l = Audio.StreamStats;
                        Debug.Log($"[AudioStream] loop at 2 s: playing {_loop.IsPlaying}, read {l.BytesRead}, refills {l.Refills}, underruns {l.Underruns}");
                        Audio.Stop(_loop);
                        _loop = default;
                    }
                    if (t < 4.0)
                        return;
                    AudioStreamStats s = Audio.StreamStats;
                    Debug.Log($"[AudioStream] at 4 s: long playing {_long.IsPlaying}, {s.Streams} streams, refills {s.Refills}, read {s.BytesRead}, underruns {s.Underruns}");
                    Audio.Stop(_long);
                    _stage = 3;
                    break;
                }
                case 3:
                {
                    AudioStreamStats s = Audio.StreamStats;
                    Debug.Log($"[AudioStream] after stop: {s.Streams} streams, buffers {s.BufferedBytes} bytes, underruns {s.Underruns}");
                    Debug.Log("[AudioStream] done");
                    _stage = 4;
                    break;
                }
            }
        }
    }
}
