// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.mcp;
using xgEditor.CoreCLR;

namespace xgMCP.CoreCLR
{
    // audio_events_get, audio_events_edit and audio_play: the project's audio events (ProjectSettings/AudioEvents/*.xcu
    // and clips used as events) as the Audio Events editor shows them.
    internal static class AudioCommands
    {
        public static void Register(CommandHost host)
        {
            host.Add(new MCPTool("audio_events_get",
                "The project's audio events: events with variations (ProjectSettings/AudioEvents/*.xcu) and clips used as events. " +
                "Without id: the list (filter by text in the id). With id: one event with its settings and variations.",
                CommandKind.Read, MCPTool.Arguments(
                    ("id", "string", "An Event ID or GUID for one event."),
                    ("search", "string", "List: only events whose id contains this text."),
                    ("limit", "integer", "List: how many at most (default 100, up to 500).")),
                Get));
            host.Add(new MCPTool("audio_events_edit",
                "Creates, changes or removes an event with variations, or sets a clip's Use As. Saved at once; only what is given changes. " +
                "Adding an Event clip makes it a Variation whose old uses play this event; a Both clip stays Both.",
                CommandKind.AssetEdit, MCPTool.Arguments(
                    ("action", "string", "create (new event called id), set (change the event), remove (delete the event; its clips stay), useAs (set a clip's Use As)."),
                    ("id", "string", "create: the new Event ID. set, remove: the event's id or GUID."),
                    ("rename", "string", "set: a new Event ID (also renames its file)."),
                    ("volume", "array", "set: [min, max]."),
                    ("pitch", "array", "set: [min, max]."),
                    ("distance", "array", "set: [min, max] in metres."),
                    ("loop", "boolean", "set."),
                    ("spatial", "boolean", "set: 3D."),
                    ("maxPlaying", "integer", "set: 0 = no limit."),
                    ("bus", "string", "set."),
                    ("excludeFromBuild", "boolean", "set."),
                    ("tags", "array", "set: the event's tags (replaces them)."),
                    ("add", "array", "create, set: clips to add as variations: [\"Assets/...ogg\"] or [{clip, weight}]."),
                    ("removeClips", "array", "set: clip paths to take out."),
                    ("weights", "object", "set: {\"Assets/...ogg\": weight}."),
                    ("clip", "string", "useAs: the clip's asset path."),
                    ("useAs", "string", "useAs: event, variation or both."),
                    ("oldUsesPlay", "string", "useAs variation: the event (id or GUID) that what already played the clip plays.")),
                Edit) { Preview = Describe });
            host.Add(new MCPTool("audio_play",
                "Plays an audio event in the editor (needs an audio backend) and reports which variation, volume and pitch it picked.",
                CommandKind.Read, MCPTool.Arguments(
                    ("id", "string", "The Event ID or GUID."),
                    ("times", "integer", "Play it this many times (default 1, up to 32) to see the variety; each play is stopped right after.")),
                Play));
        }

        private static AudioEventEntry Find(string? id) =>
            (id is null ? null : AudioEventLibrary.FindId(id) ?? AudioEventLibrary.Find(id))
            ?? throw new MCPException($"No audio event is called '{id}'.");

        private static float[]? Pair(MCPArguments arguments, string name)
        {
            if (arguments.Node(name) is not JsonArray array)
                return null;
            if (array.Count != 2 || array.Any(n => n is not JsonValue v || !v.TryGetValue(out double _)))
                throw new MCPException($"{name} must be [min, max].");
            return new[] { (float)array[0]!.GetValue<double>(), (float)array[1]!.GetValue<double>() };
        }

        private static JsonArray Strings(IEnumerable<string> values) => new(values.Select(v => (JsonNode)v).ToArray());

        // ------------------------------------------------------------
        // Reading
        // ------------------------------------------------------------
        private static JsonNode Get(MCPArguments arguments)
        {
            AudioEventLibrary.RebuildNow();
            if (arguments.Text("id") is { } id)
                return Detail(Find(id));
            string? search = arguments.Text("search");
            List<JsonNode> items = AudioEventLibrary.Entries
                .Where(e => search is null || e.Id.Contains(search, StringComparison.OrdinalIgnoreCase))
                .OrderBy(e => e.Id, StringComparer.OrdinalIgnoreCase)
                .Select(e => (JsonNode)new JsonObject
                {
                    ["id"] = e.Id,
                    ["guid"] = e.Guid,
                    ["kind"] = e.Kind == AudioEventKind.Clip ? "clip" : "variations",
                    ["variations"] = e.File?.Variations.Count ?? 0,
                    ["path"] = e.Kind == AudioEventKind.Clip ? e.Path : Path.GetFileName(e.Path),
                }).ToList();
            JsonObject page = MCPPage.Of("events", items, 0, arguments.Range("limit", 100, 1, 500));
            page["total"] = AudioEventLibrary.Entries.Count;
            if (AudioEventLibrary.Broken.Count > 0)
                page["unreadable"] = Strings(AudioEventLibrary.Broken.Select(b => $"{Path.GetFileName(b.Path)}: {b.Error}"));
            return page;
        }

        private static JsonObject Detail(AudioEventEntry e)
        {
            JsonObject o = new() { ["id"] = e.Id, ["guid"] = e.Guid, ["kind"] = e.Kind == AudioEventKind.Clip ? "clip" : "variations" };
            if (e.IsClash)
                o["asksFor"] = e.DeclaredId;
            if (e.Clip is { } s)
            {
                o["clip"] = e.Path;
                o["useAs"] = s.UseAs.ToString().ToLowerInvariant();
                o["volume"] = s.Volume;
                o["pitch"] = s.Pitch;
                o["loop"] = s.Loop;
                o["spatial"] = s.Spatial;
                o["distance"] = new JsonArray(s.MinDistance, s.MaxDistance);
                o["maxPlaying"] = s.MaxPlaying;
            }
            if (e.File is { } f)
            {
                o["file"] = Path.GetFileName(e.Path);
                o["volume"] = new JsonArray(f.VolumeMin, f.VolumeMax);
                o["pitch"] = new JsonArray(f.PitchMin, f.PitchMax);
                o["loop"] = f.Loop;
                o["spatial"] = f.Spatial;
                o["distance"] = new JsonArray(f.MinDistance, f.MaxDistance);
                o["maxPlaying"] = f.MaxPlaying;
                o["bus"] = f.Bus;
                o["excludeFromBuild"] = f.ExcludeFromBuild;
                o["tags"] = Strings(f.Tags);
                float[] shares = f.Shares();
                JsonArray variations = new();
                for (int i = 0; i < f.Variations.Count; i++)
                    variations.Add(new JsonObject
                    {
                        ["clip"] = AudioEventLibrary.ClipPath(f.Variations[i].Clip) ?? $"(missing {f.Variations[i].Clip})",
                        ["weight"] = f.Variations[i].Weight,
                        ["share"] = MathF.Round(shares[i], 3),
                    });
                o["variations"] = variations;
            }
            return o;
        }

        // ------------------------------------------------------------
        // Editing
        // ------------------------------------------------------------
        private static string Describe(MCPArguments arguments) => arguments.Text("action") switch
        {
            "create" => $"Create the audio event {arguments.Text("id")}",
            "remove" => $"Remove the audio event {arguments.Text("id")} (its clips stay)",
            "useAs" => $"Use {arguments.Text("clip")} as {arguments.Text("useAs")}",
            _ => $"Change the audio event {arguments.Text("id")}",
        };

        private static JsonNode Edit(MCPArguments arguments)
        {
            if (PlayMode.IsActive)
                throw new MCPException("The editor is in play mode. Audio events can only be changed after it stops.");
            AudioEventLibrary.RebuildNow();
            AudioEventsDriver driver = AudioEventsDriver.Shared;
            if (driver.HasPendingChanges)
                throw new MCPException("The Audio Events editor has unsaved changes: save or revert them first.");
            string action = arguments.Text("action") ?? throw new MCPException("action is required.");
            switch (action)
            {
                case "create":
                {
                    string guid = driver.Create(arguments.Text("id") ?? string.Empty, out string? error) ?? throw new MCPException(error ?? "Not created.");
                    AddClips(arguments, driver, guid);
                    Save(driver);
                    return Detail(Find(guid));
                }
                case "set":
                {
                    AudioEventEntry e = Find(arguments.Text("id"));
                    AudioEventFile draft = driver.Draft(e.Guid) ?? throw new MCPException($"{e.Id} is a clip's own event: change it with action useAs or asset_edit on the clip.");
                    try
                    {
                        Apply(arguments, draft);
                        AddClips(arguments, driver, e.Guid);
                        if (arguments.Node("removeClips") is JsonArray remove)
                            foreach (string path in remove.Select(n => n?.GetValue<string>() ?? string.Empty))
                                if (ProjectService.Assets?.GuidOf(path) is { } clip && draft.Variations.RemoveAll(v => v.Clip == clip) == 0)
                                    throw new MCPException($"{path} isn't a variation of {e.Id}.");
                        if (arguments.Node("weights") is JsonObject weights)
                            foreach ((string path, JsonNode? value) in weights)
                            {
                                string? clip = ProjectService.Assets?.GuidOf(path);
                                int index = draft.Variations.FindIndex(v => v.Clip == clip);
                                if (index < 0 || value is not JsonValue w || !w.TryGetValue(out double weight))
                                    throw new MCPException($"{path} isn't a variation of {e.Id}, or its weight isn't a number.");
                                driver.SetWeight(e.Guid, index, (float)weight);
                            }
                        if (draft.Problem() is { } problem)
                            throw new MCPException(problem);
                        Save(driver);
                    }
                    catch
                    {
                        driver.Revert();
                        throw;
                    }
                    return Detail(Find(e.Guid));
                }
                case "remove":
                {
                    AudioEventEntry e = Find(arguments.Text("id"));
                    if (e.File is null)
                        throw new MCPException($"{e.Id} is a clip's own event; it goes away when the clip is used as a Variation.");
                    if (driver.Delete(e.Guid) is { } error)
                        throw new MCPException(error);
                    return new JsonObject { ["removed"] = e.Id };
                }
                case "useAs":
                {
                    string clip = arguments.Text("clip") ?? throw new MCPException("clip is required.");
                    if (!AudioClipAssets.IsAudioClip(clip) || ProjectService.Assets?.GuidOf(clip) is null)
                        throw new MCPException($"{clip} isn't an imported audio clip.");
                    AudioUseAs useAs = (arguments.Text("useAs") ?? string.Empty).ToLowerInvariant() switch
                    {
                        "event" => AudioUseAs.Event,
                        "variation" => AudioUseAs.Variation,
                        "both" => AudioUseAs.Both,
                        _ => throw new MCPException("useAs must be event, variation or both."),
                    };
                    string? old = arguments.Text("oldUsesPlay") is { } o ? Find(o).Guid : null;
                    if (!AssetUndo.Overwrite($"Set Use As of {AssetNames.DisplayName(clip)}", clip, () => AudioEventLibrary.SetClipUseAs(clip, useAs, old)))
                        throw new MCPException($"Could not change {clip}.");
                    AudioEventLibrary.RebuildNow();
                    return new JsonObject { ["clip"] = clip, ["useAs"] = useAs.ToString().ToLowerInvariant(), ["settings"] = AudioEventLibrary.ClipSettings(clip)?.ToString() };
                }
                default:
                    throw new MCPException("action must be create, set, remove or useAs.");
            }
        }

        private static void Apply(MCPArguments arguments, AudioEventFile draft)
        {
            if (arguments.Text("rename") is { } rename)
                draft.Id = rename;
            if (Pair(arguments, "volume") is { } v)
                (draft.VolumeMin, draft.VolumeMax) = (v[0], v[1]);
            if (Pair(arguments, "pitch") is { } p)
                (draft.PitchMin, draft.PitchMax) = (p[0], p[1]);
            if (Pair(arguments, "distance") is { } d)
                (draft.MinDistance, draft.MaxDistance) = (d[0], d[1]);
            if (arguments.Node("loop") is not null)
                draft.Loop = arguments.Flag("loop");
            if (arguments.Node("spatial") is not null)
                draft.Spatial = arguments.Flag("spatial", true);
            if (arguments.Node("maxPlaying") is not null)
                draft.MaxPlaying = arguments.Range("maxPlaying", 0, 0, 256);
            if (arguments.Text("bus") is { } bus)
                draft.Bus = bus;
            if (arguments.Node("excludeFromBuild") is not null)
                draft.ExcludeFromBuild = arguments.Flag("excludeFromBuild");
            if (arguments.Node("tags") is JsonArray tags)
                draft.Tags = tags.Select(t => TagQuery.Normalize(t?.GetValue<string>() ?? string.Empty)).Where(t => t.Length > 0).Distinct().OrderBy(t => t, StringComparer.Ordinal).ToList();
        }

        private static void AddClips(MCPArguments arguments, AudioEventsDriver driver, string guid)
        {
            if (arguments.Node("add") is not JsonArray add)
                return;
            foreach (JsonNode? item in add)
            {
                (string path, float weight) = item switch
                {
                    JsonObject o => (JSONRPC.Text(o["clip"]) ?? string.Empty, o["weight"] is JsonValue w && w.TryGetValue(out double x) ? (float)x : 1.0f),
                    _ => (JSONRPC.Text(item) ?? string.Empty, 1.0f),
                };
                if (!driver.AddVariation(guid, path, weight))
                    throw new MCPException($"{path} can't be added: it isn't an imported audio clip, or it is already a variation of this event.");
            }
        }

        private static void Save(AudioEventsDriver driver)
        {
            List<string> errors = driver.Save();
            if (errors.Count > 0)
                throw new MCPException(string.Join("; ", errors));
            AudioEventLibrary.RebuildNow();
        }

        // ------------------------------------------------------------
        // Playing
        // ------------------------------------------------------------
        private static JsonNode Play(MCPArguments arguments)
        {
            if (!Audio.IsAvailable)
                throw new MCPException("The editor has no audio backend: set \"AudioModule\": \"xgAudioMiniaudio\" in the EngineConfig.");
            AudioEventLibrary.RebuildNow();
            AudioEventEntry e = Find(arguments.Text("id"));
            int times = arguments.Range("times", 1, 1, 32);
            JsonArray plays = new();
            for (int i = 0; i < times; i++)
            {
                AudioPlay play = Audio.Play(AudioEvent.FromText(e.Guid), AudioPlayOptions.EditorPreview);
                if (!play.IsValid)
                {
                    plays.Add(new JsonObject { ["error"] = "Nothing played (missing clips, or every weight is 0)." });
                    continue;
                }
                JsonObject o = new();
                if (Audio.TryGetPlayInfo(play, out AudioPlayInfo info))
                {
                    o["variation"] = info.Variation;
                    if (e.File is { } f && info.Variation >= 0 && info.Variation < f.Variations.Count)
                        o["clip"] = AudioEventLibrary.ClipPath(f.Variations[info.Variation].Clip);
                    o["volume"] = MathF.Round(info.Volume, 3);
                    o["pitch"] = MathF.Round(info.Pitch, 3);
                }
                if (times > 1)
                    Audio.Stop(play);
                plays.Add(o);
            }
            return new JsonObject { ["id"] = e.Id, ["plays"] = plays };
        }
    }
}
