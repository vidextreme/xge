// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace xg.mcp
{
    public enum ActivityState
    {
        Waiting,
        Running,
        Done,
        Failed,
        Denied,
        NotAllowed,
        TimedOut,
        Canceled,
    }

    public enum ActivityFilter
    {
        All,
        Panel,
        External,
    }

    // One call as the Activity tab shows it.
    public sealed class ActivityEntry
    {
        internal long Began;

        public required long Call { get; init; }
        public required string Caller { get; init; }
        public required bool External { get; init; }
        public required string Tool { get; init; }
        public required string Summary { get; init; }
        public required string Arguments { get; init; }
        public required DateTime Time { get; init; }
        // Actors (ids and sceneIds) and asset paths the arguments name.
        public required IReadOnlyList<string> Targets { get; init; }
        public ActivityState State { get; internal set; }
        public DateTime Deadline { get; internal set; }
        public string Result { get; internal set; } = string.Empty;
        public int ImageBytes { get; internal set; }
        // Negative until the call ended; approval time doesn't count.
        public double Milliseconds { get; internal set; } = -1.0;

        public bool Ended => State is not (ActivityState.Waiting or ActivityState.Running);
    }

    // The calls of every caller, newest last, kept in memory only. Attach subscribes to the host; everything runs on the
    // host's Update thread.
    public sealed class ActivityLog
    {
        public const int MaxEntries = 500;
        public const int MaxText = 8000;
        private const int MaxTargets = 8;

        private static readonly JsonSerializerOptions _pretty = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        private static readonly HashSet<string> _actorKeys = new(StringComparer.Ordinal) { "actor", "actors", "parent", "camera" };

        private readonly List<ActivityEntry> _entries = new();
        private readonly Dictionary<long, ActivityEntry> _byCall = new();
        private CommandHost? _host;

        public IReadOnlyList<ActivityEntry> Entries => _entries;
        // Changes with every change of the list or of an entry.
        public int Version { get; private set; }

        public void Attach(CommandHost host)
        {
            Detach();
            _host = host;
            host.Asked += OnAsked;
            host.Started += OnStarted;
            host.Finished += OnFinished;
        }

        public void Detach()
        {
            if (_host is null)
                return;
            _host.Asked -= OnAsked;
            _host.Started -= OnStarted;
            _host.Finished -= OnFinished;
            _host = null;
        }

        // Forgets the calls that ended.
        public void Clear()
        {
            foreach (ActivityEntry entry in _entries.Where(e => e.Ended))
                _byCall.Remove(entry.Call);
            _entries.RemoveAll(e => e.Ended);
            Version++;
        }

        public static bool Matches(ActivityEntry entry, ActivityFilter filter) => filter switch
        {
            ActivityFilter.Panel => !entry.External,
            ActivityFilter.External => entry.External,
            _ => true,
        };

        private void OnAsked(MCPCall call)
        {
            ActivityEntry entry = EntryOf(call);
            entry.State = ActivityState.Waiting;
            entry.Deadline = DateTime.UtcNow + (_host?.ApprovalTimeout ?? TimeSpan.Zero);
            Version++;
        }

        private void OnStarted(MCPCall call)
        {
            ActivityEntry entry = EntryOf(call);
            entry.State = ActivityState.Running;
            entry.Began = Stopwatch.GetTimestamp();
            Version++;
        }

        private void OnFinished(MCPCall call, CallResult result)
        {
            ActivityEntry entry = EntryOf(call);
            entry.State = call.Refusal switch
            {
                CallRefusal.User => ActivityState.Denied,
                CallRefusal.Policy or CallRefusal.Plan => ActivityState.NotAllowed,
                CallRefusal.Timeout => ActivityState.TimedOut,
                _ when call.State == CallState.Canceled => ActivityState.Canceled,
                _ => result.IsError ? ActivityState.Failed : ActivityState.Done,
            };
            entry.Result = Cut(Pretty(result.Text));
            entry.ImageBytes = result.Image?.Length ?? 0;
            if (entry.Began != 0)
                entry.Milliseconds = Stopwatch.GetElapsedTime(entry.Began).TotalMilliseconds;
            Version++;
        }

        private ActivityEntry EntryOf(MCPCall call)
        {
            if (_byCall.TryGetValue(call.Id, out ActivityEntry? known))
                return known;
            ActivityEntry entry = new()
            {
                Call = call.Id,
                Caller = call.Caller.Name,
                External = !call.Caller.IsPanel,
                Tool = call.Tool.Name,
                Summary = Summarize(call.Arguments),
                Arguments = call.Arguments is { Count: > 0 } arguments ? Cut(arguments.ToJsonString(_pretty)) : string.Empty,
                Targets = TargetsOf(call.Arguments),
                Time = DateTime.Now,
            };
            _entries.Add(entry);
            _byCall[call.Id] = entry;
            while (_entries.Count > MaxEntries)
            {
                int oldest = Math.Max(_entries.FindIndex(e => e.Ended), 0);
                _byCall.Remove(_entries[oldest].Call);
                _entries.RemoveAt(oldest);
            }
            return entry;
        }

        // The arguments in one short line: what is done first, then the rest.
        public static string Summarize(JsonObject? arguments)
        {
            if (arguments is null || arguments.Count == 0)
                return string.Empty;
            if (arguments["operations"] is JsonArray operations)
            {
                string kinds = string.Join(", ", operations.OfType<JsonObject>().Select(o => JSONRPC.Text(o["op"]) ?? "?").GroupBy(o => o)
                    .Select(g => g.Count() > 1 ? $"{g.Key} x{g.Count()}" : g.Key));
                return Line(kinds);
            }
            StringBuilder text = new();
            foreach ((string key, JsonNode? value) in arguments.OrderBy(a => a.Key == "action" ? 0 : 1))
            {
                if (text.Length > 0)
                    text.Append(", ");
                string shown = JSONRPC.Text(value) ?? value?.ToJsonString(JSONRPC.Compact) ?? "null";
                text.Append(key == "action" ? shown : $"{key} {shown}");
                if (text.Length > 200)
                    break;
            }
            return Line(text.ToString());
        }

        private static string Line(string text)
        {
            string line = new(text.Take(200).Select(c => char.IsControl(c) ? ' ' : c).ToArray());
            return text.Length > 200 ? line + "..." : line;
        }

        public static List<string> TargetsOf(JsonObject? arguments)
        {
            List<string> found = new();
            Collect(arguments, null, found);
            return found;
        }

        private static void Collect(JsonNode? node, string? key, List<string> found)
        {
            if (found.Count >= MaxTargets)
                return;
            switch (node)
            {
                case JsonObject map:
                    foreach ((string name, JsonNode? value) in map)
                        Collect(value, name, found);
                    break;
                case JsonArray list:
                    foreach (JsonNode? value in list)
                        Collect(value, key, found);
                    break;
                default:
                    if (JSONRPC.Text(node) is not { Length: > 0 } text || found.Contains(text))
                        break;
                    bool asset = text.StartsWith("Assets/", StringComparison.Ordinal) && text.Length < 260 && !text.Any(char.IsControl);
                    bool actor = key is not null && _actorKeys.Contains(key) && text.Length <= 32 && text.All(char.IsAsciiHexDigit);
                    if (asset || actor)
                        found.Add(text);
                    break;
            }
        }

        private static string Pretty(string text)
        {
            if (text.Length == 0 || text[0] is not ('{' or '['))
                return text;
            try
            {
                return JsonNode.Parse(text)?.ToJsonString(_pretty) ?? text;
            }
            catch (JsonException)
            {
                return text;
            }
        }

        private static string Cut(string text) => text.Length > MaxText ? text[..MaxText] + "\n..." : text;
    }
}
