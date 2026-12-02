// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;

namespace xg.mcp
{
    // An editable copy of UserSettings/MCP.json for the settings pages: port, added profiles and connections. Keys it
    // doesn't know (at the top, in a profile or a connection) are kept as they are.
    public sealed class MCPSettingsDraft
    {
        public const string Custom = "Custom";

        public static readonly string[] Kinds = ["read", "sceneEdit", "assetEdit", "runTool", "scriptBuild", "moduleChange"];
        public static readonly string[] KindLabels = ["Read", "Scene Edits", "Asset Edits", "Run Tools", "Build Scripts", "Module Changes"];
        public static readonly string[] BuiltInProfiles = ["Read Only", MCPProfiles.Default, "Editor"];

        public sealed class Profile
        {
            public string Name = string.Empty;
            public Permission[] Permissions = (Permission[])MCPProfiles.ReadOnly.Clone();
            public JsonObject Extra = new();
        }

        public sealed class Connection
        {
            public string Id = string.Empty;
            public string Name = string.Empty;
            public bool AutoConnect = true;
            // A profile name, or Custom (then Permissions holds the connection's own set).
            public string Profile = MCPProfiles.Default;
            public Permission[] Permissions = (Permission[])MCPProfiles.ReadOnly.Clone();
            public string Token = string.Empty;
            public string Created = string.Empty;
            public JsonObject Extra = new();
        }

        private JsonObject _extra = new();

        public int Port;
        public string Owner = string.Empty;
        public readonly List<Profile> Profiles = new();
        public readonly List<Connection> Connections = new();

        public static MCPSettingsDraft Parse(JsonObject root)
        {
            MCPSettingsDraft draft = new() { _extra = (JsonObject)root.DeepClone() };
            draft.Port = root["port"] is JsonValue port && port.TryGetValue(out int value) ? value : 0;
            draft.Owner = JSONRPC.Text(root["owner"]) ?? string.Empty;
            foreach (string key in new[] { "version", "owner", "port", "profiles", "connections" })
                draft._extra.Remove(key);
            if (root["profiles"] is JsonArray profiles)
                foreach (JsonObject item in profiles.OfType<JsonObject>())
                {
                    JsonObject extra = (JsonObject)item.DeepClone();
                    extra.Remove("name");
                    extra.Remove("permissions");
                    draft.Profiles.Add(new Profile
                    {
                        Name = JSONRPC.Text(item["name"]) ?? string.Empty,
                        Permissions = MCPProfiles.Parse(item["permissions"] as JsonObject),
                        Extra = extra,
                    });
                }
            if (root["connections"] is JsonArray connections)
                foreach (JsonObject item in connections.OfType<JsonObject>())
                {
                    JsonObject extra = (JsonObject)item.DeepClone();
                    foreach (string key in new[] { "id", "name", "autoConnect", "profile", "permissions", "token", "created" })
                        extra.Remove(key);
                    Connection connection = new()
                    {
                        Id = JSONRPC.Text(item["id"]) ?? string.Empty,
                        Name = JSONRPC.Text(item["name"]) ?? string.Empty,
                        AutoConnect = item["autoConnect"] is not JsonValue auto || !auto.TryGetValue(out bool on) || on,
                        Token = JSONRPC.Text(item["token"]) ?? string.Empty,
                        Created = JSONRPC.Text(item["created"]) ?? string.Empty,
                        Extra = extra,
                    };
                    if (item["permissions"] is JsonObject own)
                    {
                        connection.Profile = Custom;
                        connection.Permissions = MCPProfiles.Parse(own);
                    }
                    else
                    {
                        connection.Profile = JSONRPC.Text(item["profile"]) ?? MCPProfiles.Default;
                    }
                    draft.Connections.Add(connection);
                }
            return draft;
        }

        public MCPSettingsDraft Clone() => Parse(ToJSON());

        public JsonObject ToJSON()
        {
            JsonObject root = new() { ["version"] = 1 };
            if (Owner.Length > 0)
                root["owner"] = Owner;
            if (Port > 0)
                root["port"] = Port;
            if (Profiles.Count > 0)
            {
                JsonArray profiles = new();
                foreach (Profile profile in Profiles)
                {
                    JsonObject item = new() { ["name"] = profile.Name, ["permissions"] = PermissionsJSON(profile.Permissions) };
                    foreach ((string key, JsonNode? value) in profile.Extra)
                        item[key] = value?.DeepClone();
                    profiles.Add(item);
                }
                root["profiles"] = profiles;
            }
            JsonArray connections = new();
            foreach (Connection connection in Connections)
            {
                JsonObject item = new() { ["id"] = connection.Id, ["name"] = connection.Name, ["autoConnect"] = connection.AutoConnect };
                if (connection.Profile == Custom)
                    item["permissions"] = PermissionsJSON(connection.Permissions);
                else
                    item["profile"] = connection.Profile;
                item["token"] = connection.Token;
                if (connection.Created.Length > 0)
                    item["created"] = connection.Created;
                foreach ((string key, JsonNode? value) in connection.Extra)
                    item[key] = value?.DeepClone();
                connections.Add(item);
            }
            root["connections"] = connections;
            foreach ((string key, JsonNode? value) in _extra)
                root[key] = value?.DeepClone();
            return root;
        }

        // The parts each page owns, as text, to tell which page has changes.
        public string ServerText => Port.ToString();
        public string ProfilesText => new JsonArray(Profiles.Select(p => (JsonNode)new JsonObject { ["name"] = p.Name, ["permissions"] = PermissionsJSON(p.Permissions) }).ToArray()).ToJsonString();
        public string ConnectionsText => ToJSON()["connections"]!.ToJsonString();

        public IEnumerable<string> ProfileNames => BuiltInProfiles.Concat(Profiles.Select(p => p.Name));

        public Permission[] PermissionsOf(string profile) =>
            MCPProfiles.BuiltIn(profile) ?? Profiles.Find(p => p.Name == profile)?.Permissions ?? MCPProfiles.ReadOnly;

        public Permission[] PermissionsOf(Connection connection) => connection.Profile == Custom ? connection.Permissions : PermissionsOf(connection.Profile);

        public int UsersOf(string profile) => Connections.Count(c => c.Profile == profile);

        public Connection AddConnection(string name, DateTime now)
        {
            Connection connection = new()
            {
                Id = Guid.NewGuid().ToString("N")[..12],
                Name = name.Trim(),
                Token = MCPConnections.NewToken(),
                Created = now.ToUniversalTime().ToString("s") + "Z",
            };
            Connections.Add(connection);
            return connection;
        }

        // Starts a copy of Ask First's permissions.
        public Profile AddProfile(string name)
        {
            Profile profile = new() { Name = name.Trim(), Permissions = (Permission[])PermissionsOf(MCPProfiles.Default).Clone() };
            Profiles.Add(profile);
            return profile;
        }

        // Refused while a connection uses it. Returns false then.
        public bool RemoveProfile(Profile profile)
        {
            if (UsersOf(profile.Name) > 0)
                return false;
            return Profiles.Remove(profile);
        }

        public string? PortError() => Port is >= 1024 and <= 65535 ? null : "Use a port from 1024 to 65535";

        public string? ConnectionNameError(Connection connection, string name)
        {
            name = name.Trim();
            if (name.Length == 0)
                return "Enter a name";
            if (Connections.Any(c => c != connection && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)))
                return "Another connection has this name";
            return null;
        }

        public string? ProfileNameError(Profile? profile, string name)
        {
            name = name.Trim();
            if (name.Length == 0)
                return "Enter a name";
            if (string.Equals(name, Custom, StringComparison.OrdinalIgnoreCase) || BuiltInProfiles.Contains(name, StringComparer.OrdinalIgnoreCase))
                return "That name is taken by a built-in choice";
            if (Profiles.Any(p => p != profile && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
                return "Another profile has this name";
            return null;
        }

        // A connection's profile must exist.
        public string? ProfileError(Connection connection) =>
            connection.Profile == Custom || ProfileNames.Contains(connection.Profile) ? null : $"The profile \"{connection.Profile}\" doesn't exist";

        public static JsonObject PermissionsJSON(Permission[] permissions)
        {
            JsonObject result = new();
            for (int i = 0; i < Kinds.Length; i++)
                result[Kinds[i]] = (i < permissions.Length ? permissions[i] : Permission.Deny).ToString().ToLowerInvariant();
            return result;
        }
    }
}
