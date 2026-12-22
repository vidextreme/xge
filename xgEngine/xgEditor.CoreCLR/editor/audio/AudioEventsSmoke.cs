// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // Test hook XG_AUDIO_TEST=variations:<clip>,<clip>,<clip> (three audio clips under Assets, with an AudioModule): checks
    // slice 4 and logs [AudioEvents4] lines. Makes the third clip Both, creates "Footsteps" with the three clips (weights
    // 1, 1, 2) and "Other" with the first, plays Footsteps 240 times (variety of clip, volume, pitch), plays the first clip's
    // GUID (now a Variation: redirected to Footsteps) and the third's (Both: plays alone), edits Footsteps and checks that
    // only its file changed, then writes Outside.xcu from outside the editor and waits until it plays. Rewrites the
    // project's ProjectSettings/AudioEvents and the clips' metas, so use a scratch project.
    internal static class AudioEventsSmoke
    {
        private static int _frame;
        private static int _stage;
        private static int _stageFrame;
        private static Dictionary<string, DateTime> _times = new(StringComparer.OrdinalIgnoreCase);

        private static void Next()
        {
            _stage++;
            _stageFrame = _frame;
        }

        public static void Update(string clipList)
        {
            _frame++;
            if (ProjectService.Assets is not { } assets || AudioEventLibrary.Folder is not { } folder || _frame < 90 || (_frame - _stageFrame) < 60)
                return;
            string[] clips = clipList.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            string[] guids = clips.Select(c => assets.GuidOf(c) ?? string.Empty).ToArray();
            AudioEventsDriver driver = AudioEventsDriver.Shared;
            switch (_stage)
            {
                case 0:
                    if (clips.Length != 3 || guids.Any(g => g.Length == 0) || clips.Any(c => AudioEventLibrary.ClipSettings(c) is null))
                    {
                        if (_frame % 300 == 0)
                            Debug.Log($"[AudioEvents4] waiting for the clips {clipList}");
                        return;
                    }
                    foreach (string id in new[] { "Footsteps", "Other", "Outside" })
                        if (AudioEventLibrary.FindId(id) is { File: not null } old)
                            driver.Delete(old.Guid);
                    AudioEventLibrary.SetClipUseAs(clips[0], AudioUseAs.Event);
                    AudioEventLibrary.SetClipUseAs(clips[1], AudioUseAs.Event);
                    AudioEventLibrary.SetClipUseAs(clips[2], AudioUseAs.Both);
                    Debug.Log($"[AudioEvents4] reset: {AudioEventLibrary.Entries.Count} event(s)");
                    Next();
                    break;
                case 1:
                {
                    string footsteps = driver.Create("Footsteps", out string? error) ?? throw new InvalidOperationException(error);
                    driver.AddVariation(footsteps, clips[0], 1.0f);
                    driver.AddVariation(footsteps, clips[1], 1.0f);
                    driver.AddVariation(footsteps, clips[2], 2.0f);
                    string other = driver.Create("Other", out error) ?? throw new InvalidOperationException(error);
                    driver.AddVariation(other, clips[1], 1.0f);
                    List<string> errors = driver.Save();
                    Debug.Log($"[AudioEvents4] created Footsteps and Other, errors {errors.Count}: {string.Join("; ", errors)}");
                    Next();
                    break;
                }
                case 2:
                {
                    AudioEventLibrary.RebuildNow();
                    AudioEvent footsteps = Audio.Find("Footsteps");
                    if (footsteps.IsNone)
                    {
                        Debug.Log("[AudioEvents4] waiting for Footsteps");
                        return;
                    }
                    HashSet<int> variations = new();
                    HashSet<float> volumes = new(), pitches = new();
                    int[] counts = new int[3];
                    for (int i = 0; i < 240; i++)
                    {
                        AudioPlay play = Audio.Play(footsteps);
                        if (Audio.TryGetPlayInfo(play, out AudioPlayInfo info))
                        {
                            variations.Add(info.Variation);
                            if (info.Variation is >= 0 and < 3)
                                counts[info.Variation]++;
                            volumes.Add(MathF.Round(info.Volume, 3));
                            pitches.Add(MathF.Round(info.Pitch, 3));
                        }
                        Audio.Stop(play);
                    }
                    Debug.Log($"[AudioEvents4] Footsteps x240: {variations.Count} clips (counts {string.Join("/", counts)}), {volumes.Count} volumes, {pitches.Count} pitches");
                    AudioEventSettings? first = AudioEventLibrary.ClipSettings(clips[0]);
                    AudioEventSettings? third = AudioEventLibrary.ClipSettings(clips[2]);
                    string footGuid = AudioEventLibrary.FindId("Footsteps")?.Guid ?? "?";
                    Debug.Log($"[AudioEvents4] {clips[0]}: {first?.UseAs}, old uses play Footsteps {first?.OldUsesPlay == footGuid}; {clips[2]}: {third?.UseAs}; " +
                        $"picker lists the variation {AudioEventLibrary.FindId(AssetNames.DisplayName(clips[0])) is not null}");
                    AudioPlay redirected = Audio.Play(AudioEvent.FromText(guids[0]));
                    Audio.TryGetPlayInfo(redirected, out AudioPlayInfo r);
                    Debug.Log($"[AudioEvents4] old use of {clips[0]}: plays {redirected.IsValid}, event Footsteps {r.Event.ToString() == footGuid}, variation {r.Variation}");
                    Audio.Stop(redirected);
                    AudioPlay alone = Audio.Play(AudioEvent.FromText(guids[2]));
                    Audio.TryGetPlayInfo(alone, out AudioPlayInfo a);
                    Debug.Log($"[AudioEvents4] {clips[2]} (Both) alone: plays {alone.IsValid}, own event {a.Event.ToString() == guids[2]}, variation {a.Variation}");
                    Audio.Stop(alone);
                    _times = Directory.GetFiles(folder, "*.xcu").ToDictionary(p => p, File.GetLastWriteTimeUtc, StringComparer.OrdinalIgnoreCase);
                    Next();
                    break;
                }
                case 3:
                {
                    string guid = AudioEventLibrary.FindId("Footsteps")!.Guid;
                    AudioEventFile draft = driver.Draft(guid)!;
                    draft.VolumeMin = 0.5f;
                    driver.Save();
                    string[] changed = Directory.GetFiles(folder, "*.xcu")
                        .Where(p => !_times.TryGetValue(p, out DateTime t) || File.GetLastWriteTimeUtc(p) != t).Select(Path.GetFileName).ToArray()!;
                    Debug.Log($"[AudioEvents4] edited Footsteps: changed files {string.Join(", ", changed)} of {_times.Count}");
                    AudioEventFile outside = AudioEventFile.Create("Outside");
                    outside.Variations.Add(new AudioVariationEntry(guids[1], AssetNames.DisplayName(clips[1]), 1.0f));
                    outside.Write(Path.Combine(folder, AudioEventFile.FileNameOf("Outside")));
                    Debug.Log("[AudioEvents4] wrote Outside.xcu from outside the editor");
                    Next();
                    break;
                }
                case 4:
                {
                    bool known = AudioEventLibrary.FindId("Outside") is not null;
                    AudioPlay play = known ? Audio.Play("Outside") : default;
                    if (!known && _frame - _stageFrame < 900)
                        return;
                    Debug.Log($"[AudioEvents4] Outside picked up {known} after {_frame - _stageFrame} frames, plays {play.IsValid}");
                    if (play.IsValid)
                        Audio.Stop(play);
                    Debug.Log("[AudioEvents4] done");
                    Next();
                    break;
                }
            }
        }
    }
}
