// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using xg.editor;

namespace xg.mcp
{
    public enum Permission
    {
        Allow,
        Ask,
        Deny,
    }

    // Who makes a call: a connection from the settings file, or one added for a session. Fields are written on the main
    // thread and by the transport (LastCall, Client); each is a single reference or 64-bit value.
    public sealed class MCPCaller
    {
        private long _lastCall;

        public MCPCaller(string id, string name)
        {
            Id = id;
            Name = name;
        }

        public string Id { get; }
        public string Name { get; internal set; }
        // Name and version the client sent in initialize; empty until it does.
        public string Client { get; internal set; } = string.Empty;
        // Added for a session by the prompt panel, not a connection from the settings file.
        public bool IsPanel { get; init; }
        public volatile bool Accepted = true;
        public Permission[] Permissions { get; internal set; } = MCPProfiles.ReadOnly;
        public DateTime LastCall
        {
            get => new(Interlocked.Read(ref _lastCall), DateTimeKind.Utc);
            internal set => Interlocked.Exchange(ref _lastCall, value.Ticks);
        }

        public string State => !Accepted ? "disconnected" : DateTime.UtcNow - LastCall < TimeSpan.FromSeconds(60) ? "connected" : "waiting";
    }

    // Named permission sets, one Permission per CommandKind.
    public static class MCPProfiles
    {
        public const string Default = "Ask First";

        public static readonly Permission[] ReadOnly = [Permission.Allow, Permission.Deny, Permission.Deny, Permission.Deny, Permission.Deny, Permission.Deny];
        private static readonly Permission[] _askFirst = [Permission.Allow, Permission.Ask, Permission.Ask, Permission.Ask, Permission.Ask, Permission.Deny];
        private static readonly Permission[] _editor = [Permission.Allow, Permission.Allow, Permission.Allow, Permission.Allow, Permission.Allow, Permission.Ask];

        public static Permission[]? BuiltIn(string name) => name switch
        {
            "Read Only" => ReadOnly,
            Default => _askFirst,
            "Editor" => _editor,
            _ => null,
        };

        // { "read": "allow", "sceneEdit": "ask", ... }; a missing or unknown value is Deny, except Read (Allow).
        public static Permission[] Parse(JsonObject? values)
        {
            string[] keys = ["read", "sceneEdit", "assetEdit", "runTool", "scriptBuild", "moduleChange"];
            Permission[] result = new Permission[keys.Length];
            for (int i = 0; i < keys.Length; i++)
                result[i] = JSONRPC.Text(values?[keys[i]])?.ToLowerInvariant() switch
                {
                    "allow" => Permission.Allow,
                    "ask" => Permission.Ask,
                    null when i == 0 => Permission.Allow,
                    _ => Permission.Deny,
                };
            return result;
        }
    }

    // UserSettings/MCP.json (port, profiles, connections with their tokens) and UserSettings/MCP.state.json (last use).
    // The main thread loads it; the transport only looks tokens up in an immutable table.
    public sealed class MCPConnections
    {
        public const string FileName = "MCP.json";
        public const string StateFileName = "MCP.state.json";

        private readonly string _path;
        private readonly string _statePath;
        private readonly Action<string> _warn;
        private readonly Dictionary<string, MCPCaller> _saved = new(StringComparer.Ordinal);
        private readonly Dictionary<string, MCPCaller> _session = new(StringComparer.Ordinal);
        private Dictionary<string, MCPCaller> _fileTokens = new(StringComparer.Ordinal);
        private volatile Dictionary<string, MCPCaller> _byToken = new(StringComparer.Ordinal);
        private DateTime _fileTime = DateTime.MinValue;
        private string _stateText = string.Empty;
        private DateTime _stateTime = DateTime.MinValue;

        public MCPConnections(string userSettings, Action<string> warn)
        {
            _path = Path.Combine(userSettings, FileName);
            _statePath = Path.Combine(userSettings, StateFileName);
            _warn = warn;
        }

        public int Port { get; private set; }
        public IReadOnlyCollection<MCPCaller> Callers => _saved.Values.Concat(_session.Values).ToArray();

        // A connection was dropped or disconnected: its queued calls must go.
        public event Action<MCPCaller>? Refused;

        // True when the project's .gitignore keeps UserSettings out of the repository.
        public static bool IsIgnored(string projectRoot)
        {
            string file = Path.Combine(projectRoot, ".gitignore");
            if (!File.Exists(file))
                return false;
            bool ignored = false;
            foreach (string raw in File.ReadLines(file))
            {
                string line = raw.Trim().TrimEnd('/').TrimStart('/');
                if (line is "UserSettings" or "UserSettings/*" or "UserSettings/**")
                    ignored = true;
                else if (line.StartsWith("!UserSettings", StringComparison.Ordinal) || line.StartsWith("!/UserSettings", StringComparison.Ordinal))
                    ignored = false;
            }
            return ignored;
        }

        // Identifies this machine and user without storing either.
        public static string Owner() => Hash($"{Environment.MachineName}|{Environment.UserName}".ToLowerInvariant());

        public static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

        public static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

        // Reads the file when it changed. A missing file means no connections; an unreadable one keeps the last good
        // state and is never rewritten. Returns true when something was loaded.
        public bool Reload()
        {
            DateTime time = File.Exists(_path) ? File.GetLastWriteTimeUtc(_path) : DateTime.MaxValue;
            if (time == _fileTime)
                return false;
            _fileTime = time;
            if (time == DateTime.MaxValue)
            {
                Apply(new JsonObject());
                return true;
            }
            JsonObject root;
            try
            {
                root = JsonNode.Parse(JSONFile.ReadShared(_path), null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
                    ?? throw new JsonException("not an object");
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                _warn($"{FileName} can't be read and was left as it is: {e.Message}");
                return false;
            }
            if (JSONRPC.Text(root["owner"]) is string owner && owner != Owner())
                TakeOver(root);
            Apply(root);
            return true;
        }

        public MCPCaller? Find(string token) => _byToken.TryGetValue(Hash(token), out MCPCaller? caller) ? caller : null;

        // A caller that exists only while xge runs, with its own token.
        public MCPCaller AddCaller(string name, Permission[] permissions, out string token)
        {
            token = NewToken();
            MCPCaller caller = new("session-" + Guid.NewGuid().ToString("N")[..8], name) { Permissions = permissions, IsPanel = true };
            _session[Hash(token)] = caller;
            Publish();
            return caller;
        }

        public void RemoveCaller(MCPCaller caller)
        {
            foreach (string key in _session.Where(p => p.Value == caller).Select(p => p.Key).ToArray())
                _session.Remove(key);
            Publish();
            Refuse(caller);
        }

        public void Connect(MCPCaller caller) => caller.Accepted = true;

        public void Disconnect(MCPCaller caller) => Refuse(caller);

        // Last use and client names, at most once a minute unless forced. Losing the file is harmless.
        public void SaveState(bool force)
        {
            if (!force && DateTime.UtcNow - _stateTime < TimeSpan.FromMinutes(1))
                return;
            _stateTime = DateTime.UtcNow;
            JsonObject connections = new();
            foreach (MCPCaller caller in _saved.Values.Where(c => c.LastCall.Ticks > 0).OrderBy(c => c.Id, StringComparer.Ordinal))
                connections[caller.Id] = new JsonObject { ["lastCall"] = caller.LastCall.ToString("o"), ["client"] = caller.Client };
            if (connections.Count == 0)
                return;
            string text = JSONFile.Serialize(new JsonObject { ["version"] = 1, ["connections"] = connections });
            if (text == _stateText)
                return;
            try
            {
                JSONFile.WriteText(_statePath, text);
                _stateText = text;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _warn($"{StateFileName} can't be written: {e.Message}");
            }
        }

        // The file came from another machine or user: its tokens and permissions aren't trusted here.
        private void TakeOver(JsonObject root)
        {
            if (root["connections"] is JsonArray connections)
                foreach (JsonObject connection in connections.OfType<JsonObject>())
                {
                    connection["token"] = NewToken();
                    connection["profile"] = MCPProfiles.Default;
                    connection.Remove("permissions");
                }
            root["owner"] = Owner();
            try
            {
                JSONFile.Write(_path, root);
                _fileTime = File.GetLastWriteTimeUtc(_path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _warn($"{FileName} can't be written: {e.Message}");
            }
            _warn($"{FileName} was made on another machine or by another user: every token was replaced and permissions were reset");
        }

        private void Apply(JsonObject root)
        {
            Port = root["port"] is JsonValue value && value.TryGetValue(out int port) && port is >= 1024 and <= 65535 ? port : 0;
            Dictionary<string, Permission[]> profiles = new(StringComparer.Ordinal);
            if (root["profiles"] is JsonArray list)
                foreach (JsonObject profile in list.OfType<JsonObject>())
                    if (JSONRPC.Text(profile["name"]) is string name)
                        profiles[name] = MCPProfiles.Parse(profile["permissions"] as JsonObject);

            JsonObject? state = ReadState();
            Dictionary<string, MCPCaller> tokens = new(StringComparer.Ordinal);
            HashSet<string> kept = new(StringComparer.Ordinal);
            if (root["connections"] is JsonArray connections)
                foreach (JsonObject connection in connections.OfType<JsonObject>())
                {
                    string? id = JSONRPC.Text(connection["id"]);
                    string? token = JSONRPC.Text(connection["token"]);
                    if (string.IsNullOrEmpty(id) || token is null || token.Length < 32 || !kept.Add(id))
                    {
                        _warn($"{FileName}: a connection without a unique id and a token of at least 32 characters was skipped");
                        continue;
                    }
                    string name = JSONRPC.Text(connection["name"]) ?? id;
                    if (!_saved.TryGetValue(id, out MCPCaller? caller))
                    {
                        bool auto = connection["autoConnect"] is not JsonValue flag || !flag.TryGetValue(out bool on) || on;
                        caller = new MCPCaller(id, name) { Accepted = auto };
                        _saved[id] = caller;
                        if (state?[id] is JsonObject known)
                        {
                            caller.Client = JSONRPC.Text(known["client"]) ?? string.Empty;
                            if (DateTime.TryParse(JSONRPC.Text(known["lastCall"]), null, System.Globalization.DateTimeStyles.RoundtripKind, out DateTime last))
                                caller.LastCall = last.ToUniversalTime();
                        }
                    }
                    caller.Name = name;
                    caller.Permissions = PermissionsOf(connection, name, profiles);
                    tokens[Hash(token)] = caller;
                }
            foreach (MCPCaller gone in _saved.Values.Where(c => !kept.Contains(c.Id)).ToArray())
            {
                _saved.Remove(gone.Id);
                Refuse(gone);
            }
            _fileTokens = tokens;
            Publish();
        }

        private Permission[] PermissionsOf(JsonObject connection, string name, Dictionary<string, Permission[]> profiles)
        {
            if (connection["permissions"] is JsonObject custom)
                return MCPProfiles.Parse(custom);
            string profile = JSONRPC.Text(connection["profile"]) ?? MCPProfiles.Default;
            if (MCPProfiles.BuiltIn(profile) is { } builtIn)
                return builtIn;
            if (profiles.TryGetValue(profile, out Permission[]? own))
                return own;
            _warn($"{FileName}: {name} uses the unknown profile \"{profile}\"; it can only read");
            return MCPProfiles.ReadOnly;
        }

        private JsonObject? ReadState()
        {
            try
            {
                return File.Exists(_statePath) ? (JsonNode.Parse(JSONFile.ReadShared(_statePath)) as JsonObject)?["connections"] as JsonObject : null;
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        private void Refuse(MCPCaller caller)
        {
            caller.Accepted = false;
            Refused?.Invoke(caller);
        }

        private void Publish()
        {
            Dictionary<string, MCPCaller> all = new(_fileTokens, StringComparer.Ordinal);
            foreach ((string hash, MCPCaller caller) in _session)
                all[hash] = caller;
            _byToken = all;
        }
    }
}
