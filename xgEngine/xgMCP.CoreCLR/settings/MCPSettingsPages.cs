// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;
using xg.mcp;

namespace xgMCP.CoreCLR
{
    // One draft of UserSettings/MCP.json shared by the three pages while the dialog is open: each page owns a part
    // (port, profiles, connections), and the first page applied writes the whole file. An unreadable file is shown and
    // never written.
    internal sealed class MCPSettingsData
    {
        private static MCPSettingsData? _shared;
        private int _refs;

        private MCPSettingsData(string userSettings)
        {
            File = new SettingsFile(Path.Combine(userSettings, MCPConnections.FileName));
            UserSettings = userSettings;
            Saved = MCPSettingsDraft.Parse(File.Draft);
            Draft = Saved.Clone();
        }

        public string UserSettings { get; }
        public SettingsFile File { get; }
        public MCPSettingsDraft Saved { get; private set; }
        public MCPSettingsDraft Draft { get; private set; }
        public string? LoadError => File.Error is null ? null : $"{MCPConnections.FileName} can't be read, so it's left as it is: {File.Error}";

        public static MCPSettingsData Acquire(string projectRoot)
        {
            _shared ??= new MCPSettingsData(Path.Combine(projectRoot, "UserSettings"));
            _shared._refs++;
            return _shared;
        }

        public void Release()
        {
            if (--_refs <= 0 && ReferenceEquals(_shared, this))
                _shared = null;
        }

        public bool ServerChanged => Draft.ServerText != Saved.ServerText;
        public bool ProfilesChanged => Draft.ProfilesText != Saved.ProfilesText;
        public bool ConnectionsChanged => Draft.ConnectionsText != Saved.ConnectionsText;

        public void Apply()
        {
            if (File.Error is not null || !(ServerChanged || ProfilesChanged || ConnectionsChanged))
                return;
            if (Draft.Owner.Length == 0)
                Draft.Owner = MCPConnections.Owner();
            JSONFile.Write(File.Path, Draft.ToJSON());
            Saved = Draft.Clone();
            Commands.ReloadSettings();
            Debug.Log($"[MCP] Settings applied: {Draft.Connections.Count} connection(s), {Draft.Profiles.Count} added profile(s)");
        }

        public void RevertServer() => Draft.Port = Saved.Port;

        public void RevertProfiles()
        {
            Draft.Profiles.Clear();
            Draft.Profiles.AddRange(Saved.Clone().Profiles);
        }

        public void RevertConnections()
        {
            Draft.Connections.Clear();
            Draft.Connections.AddRange(Saved.Clone().Connections);
        }
    }

    internal abstract class MCPSettingsDriver : ISettingsDriver
    {
        protected MCPSettingsDriver(SettingsPageContext context)
        {
            Context = context;
            Data = MCPSettingsData.Acquire(context.ProjectRoot);
        }

        public SettingsPageContext Context { get; }
        public MCPSettingsData Data { get; }
        public string? LoadError => Data.LoadError;
        public abstract bool HasPendingChanges { get; }

        public void Apply() => Data.Apply();

        public abstract void Revert();

        public void Dispose() => Data.Release();

        // The member of the settings file this page edits.
        protected abstract string Part { get; }

        string IUndoDraft.UndoName => "MCP " + UndoLabels.Title(Part);
        string IUndoDraft.UndoKind => "Settings";
        string? IUndoDraft.DescribeUndo(string before, string after) => "Edit MCP " + UndoLabels.Title(Part);

        string? IUndoDraft.CaptureUndo() => LoadError is null ? new JsonObject { [Part] = Data.Draft.ToJSON()[Part]?.DeepClone() }.ToJsonString() : null;

        void IUndoDraft.RestoreUndo(string state) => Restored(MCPSettingsDraft.Parse(JsonNode.Parse(state)!.AsObject()));

        protected abstract void Restored(MCPSettingsDraft state);
    }

    // Shared drawing for the MCP pages: ToggleButton rows and radio segments.
    internal static class MCPSettingsGUI
    {
        public const float Row = 22.0f;

        public static readonly string[] PermissionLabels = ["Allow", "Ask", "Deny"];

        public static bool Button(string id, string label, Icon icon, string? tooltip, bool enabled = true, bool accent = false)
        {
            float width = ToggleButton.Measure(label, null, false) - (icon == Icon.None ? 14.0f : 0.0f);
            using var canvas = Gui.Canvas(id + "_canvas", new Vector2(width, Row));
            return ToggleButton.Draw(canvas.Draw, id, Rect.FromXYWH(0.0f, 0.0f, width, Row), icon, null, label, null, tooltip, accent, enabled, ToggleDot.None).Clicked();
        }

        public static bool IconButton(string id, Icon icon, string tooltip, bool enabled = true)
        {
            using var canvas = Gui.Canvas(id + "_canvas", new Vector2(Row + 4.0f, Row));
            return ToggleButton.Draw(canvas.Draw, id, Rect.FromXYWH(0.0f, 0.0f, Row + 4.0f, Row), icon, null, null, null, tooltip, false, enabled, ToggleDot.None).Clicked();
        }

        // One-of choices as radio cells in a SegmentBg backing, wrapping into rows when they don't fit width. Returns the
        // clicked index, or -1. selected may be -1 (none, e.g. a mixed multi-selection). When not enabled, the selected
        // cell still shows as on and the others are dim.
        public static int Radio(string id, IReadOnlyList<string> labels, int selected, bool enabled, float width = 0.0f, float cellWidth = 0.0f)
        {
            if (width <= 0.0f)
                width = MathF.Max(Gui.AvailableSize.x, 60.0f);
            float[] widths = labels.Select(l => cellWidth > 0.0f ? cellWidth : MathF.Max(ToggleButton.Measure(l, null, false) - 4.0f, 56.0f)).ToArray();
            List<List<int>> rows = new() { new List<int>() };
            float x = 2.0f;
            for (int i = 0; i < labels.Count; i++)
            {
                if (rows[^1].Count > 0 && x + widths[i] + 2.0f > width)
                {
                    rows.Add(new List<int>());
                    x = 2.0f;
                }
                rows[^1].Add(i);
                x += widths[i] + 2.0f;
            }
            float height = rows.Count * (Row + 2.0f) + 2.0f;
            float used = rows.Max(r => r.Sum(i => widths[i] + 2.0f)) + 2.0f;
            int clicked = -1;
            using var canvas = Gui.Canvas(id, new Vector2(used, height));
            Painter draw = canvas.Draw;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, used, height), Style.Color(StyleColor.SegmentBg), 3.0f);
            float y = 2.0f;
            foreach (List<int> row in rows)
            {
                x = 2.0f;
                foreach (int i in row)
                {
                    bool live = enabled || i == selected;
                    if (ToggleButton.Draw(draw, $"{id}_{i}", Rect.FromXYWH(x, y, widths[i], Row), Icon.None, null, labels[i], null, null, i == selected, live, ToggleDot.Radio).Clicked()
                        && enabled)
                        clicked = i;
                    x += widths[i] + 2.0f;
                }
                y += Row + 2.0f;
            }
            return clicked;
        }

        // A dim sub-heading inside a card.
        public static void Heading(string text)
        {
            Gui.Space(4.0f);
            using (Gui.Font(FontStyle.Bold))
                Gui.Label(text);
        }

        public static Color32 StateColor(string state) => state switch
        {
            "connected" => new Color32(96, 190, 110, 255),
            "waiting" => Style.Color(StyleColor.IconWarning),
            _ => Style.Color(StyleColor.TextDim),
        };

        public static string StateLabel(string state) => state switch
        {
            "connected" => "Connected",
            "waiting" => "Waiting",
            "disconnected" => "Disconnected",
            _ => "Not applied",
        };
    }

    // MCP Server: status, address and port, where the settings are stored and whether git ignores them.
    [ProjectSettingsPage("Server", Group = "MCP", Icon = "Globe", Priority = 900, Tooltip = "The editor's control server, for every connection")]
    internal sealed class MCPServerSettingsPage : ISettingsPage
    {
        private sealed class Driver : MCPSettingsDriver
        {
            public Driver(SettingsPageContext context) : base(context) { }

            public override bool HasPendingChanges => Data.ServerChanged;

            public override void Revert() => Data.RevertServer();

            protected override string Part => "port";
            protected override void Restored(MCPSettingsDraft state) => Data.Draft.Port = state.Port;
        }

        public ISettingsDriver CreateDriver(SettingsPageContext context) => new Driver(context);

        public IReadOnlyList<SettingsCard> Describe(ISettingsDriver data)
        {
            Driver driver = (Driver)data;
            MCPSettingsDraft draft = driver.Data.Draft;
            string file = driver.Context.Relative(driver.Data.File.Path);
            SettingsCard server = new SettingsCard("Server", SettingsScope.Personal, file) { Icon = Icon.Globe }
                .Add(Setting.ReadOnly("status", "Status", Status, "Whether the server is listening, and on which address", "address listening url"))
                .Add(Setting.Int("port", "Port", () => draft.Port, value => draft.Port = value, _ => draft.PortError(),
                    "Changing it restarts the server; clients need the new address. If the port is taken, the old one stays.", "address"));
            string userSettings = driver.Context.Relative(driver.Data.UserSettings);
            bool ignored = MCPConnections.IsIgnored(driver.Context.ProjectRoot);
            SettingsCard storage = new SettingsCard("Storage", SettingsScope.Personal, userSettings + "/") { Icon = Icon.File }
                .Add(Setting.ReadOnly("settingsFile", "Connections and Profiles", () => file, keywords: "file mcp.json"))
                .Add(Setting.ReadOnly("stateFile", "Last Use", () => driver.Context.Relative(Path.Combine(driver.Data.UserSettings, MCPConnections.StateFileName)), keywords: "file state"))
                .Add(Setting.ReadOnly("gitignore", "Git", () => ignored ? "UserSettings/ is ignored" : "UserSettings/ isn't ignored: add it to .gitignore",
                    "Tokens are kept in UserSettings/, which must never be committed", "gitignore ignore commit"));
            return [server, storage];
        }

        private static string Status()
        {
            if (Commands.ListenError is string error)
                return error;
            int port = Commands.ListeningPort;
            return port == 0 ? "Not listening (no port set)" : $"Listening on http://127.0.0.1:{port}/mcp";
        }
    }

    // MCP Profiles: the named permission sets side by side; built-in ones are fixed.
    [ProjectSettingsPage("Profiles", Group = "MCP", Icon = "Stack", Priority = 910, Tooltip = "Named permission sets that connections use")]
    internal sealed class MCPProfilesSettingsPage : ISettingsPage
    {
        private const float LabelWidth = 120.0f;
        private const float ColumnWidth = 164.0f;

        private sealed class Driver : MCPSettingsDriver
        {
            public Driver(SettingsPageContext context) : base(context) { }

            public override bool HasPendingChanges => Data.ProfilesChanged;

            public override void Revert() => Data.RevertProfiles();

            protected override string Part => "profiles";

            protected override void Restored(MCPSettingsDraft state)
            {
                Data.Draft.Profiles.Clear();
                Data.Draft.Profiles.AddRange(state.Profiles);
            }
        }

        public ISettingsDriver CreateDriver(SettingsPageContext context) => new Driver(context);

        public IReadOnlyList<SettingsCard> Describe(ISettingsDriver data)
        {
            Driver driver = (Driver)data;
            MCPSettingsDraft draft = driver.Data.Draft;
            SettingsCard card = new(
                "Profiles", SettingsScope.Personal, driver.Context.Relative(driver.Data.File.Path))
            {
                Icon = Icon.Stack,
                Description = "Changing a profile changes every connection that uses it. Built-in profiles are fixed; a profile in use can't be removed.",
                DrawBody = () => DrawTable(driver),
            };
            foreach (string name in draft.ProfileNames)
                card.Add(new Setting("profile." + name, name, () => { }) { Keywords = "profile permissions", SearchOnly = true });
            foreach (MCPSettingsDraft.Profile profile in draft.Profiles)
                card.Add(new Setting("name." + profile.Name, profile.Name, () => { })
                {
                    SearchOnly = true,
                    Validate = () => draft.ProfileNameError(profile, profile.Name),
                });
            return [card];
        }

        private static void DrawTable(Driver driver)
        {
            MCPSettingsDraft draft = driver.Data.Draft;
            if (MCPSettingsGUI.Button("##add_profile", "Add Profile...", Icon.Plus, "Add a profile, starting from Ask First"))
                driver.Context.PromptName(new SettingsNamePrompt
                {
                    Title = "Add Profile",
                    Context = "A named permission set for MCP connections",
                    Name = "New Profile",
                    Validate = name => draft.ProfileNameError(null, name),
                    Commit = name =>
                    {
                        draft.AddProfile(name);
                        return null;
                    },
                });
            Gui.Space(4.0f);
            List<string> names = draft.ProfileNames.ToList();
            float rowHeight = MCPSettingsGUI.Row + 4.0f;
            float textY = MathF.Round((rowHeight - Gui.MeasureText("A").y) * 0.5f);
            float height = 56.0f + MCPSettingsDraft.Kinds.Length * (MCPSettingsGUI.Row + 6.0f) + 20.0f;
            using ScrollAreaScope area = Gui.ScrollArea("##profiles_table", new Vector2(0.0f, height), ScrollAreaFlags.Horizontal);
            if (!area.IsOpen)
                return;
            using (Gui.Vertical())
            {
                using (var header = Gui.Canvas("##labels_header", new Vector2(LabelWidth, 52.0f)))
                    header.Draw.Text(new Vector2(0.0f, 4.0f), Style.Color(StyleColor.TextDim), "Profile");
                foreach (string label in MCPSettingsDraft.KindLabels)
                {
                    using var row = Gui.Canvas("##kind_" + label, new Vector2(LabelWidth, rowHeight));
                    row.Draw.Text(new Vector2(0.0f, textY), Style.Color(StyleColor.Text), label);
                }
            }
            for (int column = 0; column < names.Count; column++)
            {
                string name = names[column];
                MCPSettingsDraft.Profile? own = draft.Profiles.Find(p => p.Name == name);
                Permission[] permissions = draft.PermissionsOf(name);
                int users = draft.UsersOf(name);
                using (Gui.Id(column))
                using (Gui.Vertical())
                {
                    using (Gui.Horizontal(4.0f))
                    {
                        using (var header = Gui.Canvas("##header", new Vector2(ColumnWidth - (own is null ? 0.0f : 30.0f), 52.0f)))
                        {
                            using (Gui.Font(FontStyle.Bold))
                                header.Draw.Text(new Vector2(0.0f, 4.0f), Style.Color(StyleColor.Text), name);
                            header.Draw.Text(new Vector2(0.0f, 24.0f), Style.Color(StyleColor.TextDim),
                                (own is null ? "Built-in, " : string.Empty) + $"{users} connection{(users == 1 ? string.Empty : "s")}");
                        }
                        if (own is not null)
                        {
                            bool remove = MCPSettingsGUI.IconButton("##remove", Icon.Trash,
                                users > 0 ? $"In use by {users} connection(s); change them first" : "Remove this profile", users == 0);
                            if (remove)
                                draft.RemoveProfile(own);
                        }
                    }
                    for (int kind = 0; kind < MCPSettingsDraft.Kinds.Length; kind++)
                    {
                        using (Gui.Id(kind))
                        {
                            int clicked = MCPSettingsGUI.Radio("##perm", MCPSettingsGUI.PermissionLabels, (int)permissions[kind], own is not null, ColumnWidth, 52.0f);
                            if (clicked >= 0 && own is not null)
                                own.Permissions[kind] = (Permission)clicked;
                        }
                    }
                }
                Gui.Space(10.0f);
            }
        }
    }

    // MCP Connections: the list on the left finds, selects and adds; the right side shows and acts on the selection.
    [ProjectSettingsPage("Connections", Group = "MCP", Icon = "Link", Priority = 920, Tooltip = "Each client's name, access and permissions")]
    internal sealed class MCPConnectionsSettingsPage : ISettingsPage
    {
        private const float ListWidth = 230.0f;
        private const float MinBodyHeight = 300.0f;
        private const float RowHeight = 24.0f;

        private sealed class Driver : MCPSettingsDriver
        {
            public Driver(SettingsPageContext context) : base(context) { }

            public readonly HashSet<string> Selected = new(StringComparer.Ordinal);
            public string? Anchor;
            public readonly TextBuffer Filter = new(128);
            public readonly bool[] ShowStates = [true, true, true];
            public ListState List = new() { RowHeight = RowHeight };
            public bool ShowToken;
            public readonly TextBuffer Name = new(256);
            public string? NameFor;

            public override bool HasPendingChanges => Data.ConnectionsChanged;

            public override void Revert()
            {
                Data.RevertConnections();
                NameFor = null;
                Selected.RemoveWhere(id => Data.Draft.Connections.All(c => c.Id != id));
            }

            protected override string Part => "connections";

            protected override void Restored(MCPSettingsDraft state)
            {
                Data.Draft.Connections.Clear();
                Data.Draft.Connections.AddRange(state.Connections);
                NameFor = null;
                Selected.RemoveWhere(id => Data.Draft.Connections.All(c => c.Id != id));
            }
        }

        public ISettingsDriver CreateDriver(SettingsPageContext context)
        {
            Driver driver = new(context);
            if (driver.Data.Draft.Connections.FirstOrDefault() is { } first)
                driver.Selected.Add(first.Id);
            return driver;
        }

        public IReadOnlyList<SettingsCard> Describe(ISettingsDriver data)
        {
            Driver driver = (Driver)data;
            MCPSettingsDraft draft = driver.Data.Draft;
            SettingsCard card = new("Connections", SettingsScope.Personal, driver.Context.Relative(driver.Data.File.Path))
            {
                Icon = Icon.Link,
                DrawBody = () => DrawBody(driver),
            };
            foreach (MCPSettingsDraft.Connection connection in draft.Connections)
                card.Add(new Setting("connection." + connection.Id, connection.Name, () => DrawSearchRow(driver, connection))
                {
                    Keywords = "connection client " + (Live(connection)?.Client ?? string.Empty),
                    SearchOnly = true,
                    Validate = () => draft.ConnectionNameError(connection, connection.Name) ?? draft.ProfileError(connection),
                });
            return [card];
        }

        private static MCPCaller? Live(MCPSettingsDraft.Connection connection) =>
            Commands.Connections?.Callers.FirstOrDefault(c => !c.IsPanel && c.Id == connection.Id);

        private static string StateOf(MCPSettingsDraft.Connection connection) => Live(connection)?.State ?? "new";

        private static int StateIndex(string state) => state switch
        {
            "connected" => 0,
            "waiting" => 1,
            "disconnected" => 2,
            _ => 1,
        };

        private static void DrawSearchRow(Driver driver, MCPSettingsDraft.Connection connection)
        {
            using (Gui.Horizontal(6.0f))
            {
                string state = StateOf(connection);
                Gui.Label($"{connection.Name}  ·  {MCPSettingsGUI.StateLabel(state)}  ·  {(connection.Profile)}");
                Gui.FlexibleSpace();
                if (MCPSettingsGUI.Button("##show", "Show", Icon.None, "Select this connection on the Connections page"))
                {
                    driver.Selected.Clear();
                    driver.Selected.Add(connection.Id);
                    driver.Context.Show();
                }
            }
        }

        private static void DrawBody(Driver driver)
        {
            MCPSettingsDraft draft = driver.Data.Draft;
            driver.Selected.RemoveWhere(id => draft.Connections.All(c => c.Id != id));
            float height = MathF.Max(driver.Context.FillHeight, MinBodyHeight);
            using (Gui.Horizontal(8.0f))
            {
                using (ScrollAreaScope left = Gui.ScrollArea("##connections_left", new Vector2(ListWidth, height)))
                {
                    if (left.IsOpen)
                        DrawList(driver);
                }
                using (ScrollAreaScope right = Gui.ScrollArea("##connections_right", new Vector2(0.0f, height)))
                {
                    if (right.IsOpen)
                    {
                        List<MCPSettingsDraft.Connection> selected = draft.Connections.Where(c => driver.Selected.Contains(c.Id)).ToList();
                        if (selected.Count == 1)
                            DrawOne(driver, selected[0]);
                        else if (selected.Count > 1)
                            DrawMany(driver, selected);
                        else
                            Gui.Label(draft.Connections.Count == 0 ? "No connections yet. Add one with +." : "Select a connection.");
                    }
                }
            }
        }

        private static void DrawList(Driver driver)
        {
            MCPSettingsDraft draft = driver.Data.Draft;
            using (Gui.Horizontal(4.0f))
            {
                Gui.SearchField("##connections_filter", driver.Filter, 0.0f);
                if (MCPSettingsGUI.IconButton("##add", Icon.Plus, "Add a connection"))
                    driver.Context.PromptName(new SettingsNamePrompt
                    {
                        Title = "Add Connection",
                        Context = "A client that may call this editor; it gets its own token",
                        Name = "New Connection",
                        Validate = name => draft.ConnectionNameError(null!, name),
                        Commit = name =>
                        {
                            MCPSettingsDraft.Connection added = draft.AddConnection(name, DateTime.UtcNow);
                            driver.Selected.Clear();
                            driver.Selected.Add(added.Id);
                            return null;
                        },
                    });
            }
            string[] labels = ["Connected", "Waiting", "Disconnected"];
            string[] states = ["connected", "waiting", "disconnected"];
            Icon[] icons = [Icon.Link, Icon.Clock, Icon.WinClose];
            int[] counts = new int[3];
            foreach (MCPSettingsDraft.Connection connection in draft.Connections)
                counts[StateIndex(StateOf(connection))]++;
            float togglesWidth = MathF.Max(Gui.AvailableSize.x, 60.0f);
            float cellWidth = MathF.Floor((togglesWidth - 8.0f) / 3.0f);
            using (var toggles = Gui.Canvas("##state_toggles", new Vector2(togglesWidth, MCPSettingsGUI.Row + 2.0f)))
            {
                Painter draw = toggles.Draw;
                draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, togglesWidth, MCPSettingsGUI.Row + 2.0f), Style.Color(StyleColor.SegmentBg), 3.0f);
                for (int i = 0; i < 3; i++)
                    if (ToggleButton.Draw(draw, "##state" + i, Rect.FromXYWH(2.0f + i * (cellWidth + 2.0f), 1.0f, cellWidth, MCPSettingsGUI.Row),
                        icons[i], MCPSettingsGUI.StateColor(states[i]), null, counts[i].ToString(),
                        $"{labels[i]}: {counts[i]}. Click to {(driver.ShowStates[i] ? "hide" : "show")} them", driver.ShowStates[i], true, ToggleDot.Check).Clicked())
                        driver.ShowStates[i] = !driver.ShowStates[i];
            }
            string filter = driver.Filter.Text.Trim();
            List<MCPSettingsDraft.Connection> rows = draft.Connections
                .Where(c => driver.ShowStates[StateIndex(StateOf(c))] && (filter.Length == 0 || c.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(c => StateIndex(StateOf(c))).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
            driver.List.Count = rows.Count;
            driver.List.RowHeight = RowHeight;
            driver.List.Flags = ListFlags.NoStripes;
            using ListScope list = Gui.List("##connections_list", ref driver.List, new Vector2(0.0f, 0.0f));
            if (!list.IsOpen)
                return;
            float width = MathF.Max(Gui.AvailableSize.x, 1.0f);
            float lineHeight = Gui.MeasureText("A").y;
            for (int i = driver.List.First; i < driver.List.Last && i < rows.Count; i++)
            {
                MCPSettingsDraft.Connection connection = rows[i];
                bool selected = driver.Selected.Contains(connection.Id);
                using ListRowScope row = Gui.ListRow(i, selected);
                if (row.Clicked)
                    Select(driver, rows, connection);
                Painter draw = row.Draw;
                if (selected)
                    draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, 3.0f, RowHeight), Style.Color(StyleColor.Accent));
                string state = StateOf(connection);
                draw.CircleFilled(new Vector2(14.0f, RowHeight * 0.5f), 4.0f, MCPSettingsGUI.StateColor(state));
                draw.Text(new Vector2(26.0f, MathF.Round((RowHeight - lineHeight) * 0.5f)), Style.Color(selected ? StyleColor.TextSelected : StyleColor.Text), connection.Name);
                if (Live(connection) is null)
                    draw.Text(new Vector2(width - Gui.MeasureText("new").x - 8.0f, MathF.Round((RowHeight - lineHeight) * 0.5f)), Style.Color(StyleColor.TextDim), "new");
            }
        }

        private static void Select(Driver driver, List<MCPSettingsDraft.Connection> rows, MCPSettingsDraft.Connection connection)
        {
            KeyModifiers modifiers = Gui.KeyModifiers;
            if ((modifiers & KeyModifiers.Shift) != 0 && driver.Anchor is string anchor && rows.FindIndex(c => c.Id == anchor) is int from and >= 0)
            {
                int to = rows.IndexOf(connection);
                driver.Selected.Clear();
                for (int i = Math.Min(from, to); i <= Math.Max(from, to); i++)
                    driver.Selected.Add(rows[i].Id);
                return;
            }
            if ((modifiers & KeyModifiers.Ctrl) != 0)
            {
                if (!driver.Selected.Remove(connection.Id))
                    driver.Selected.Add(connection.Id);
            }
            else
            {
                driver.Selected.Clear();
                driver.Selected.Add(connection.Id);
            }
            driver.Anchor = connection.Id;
        }

        private static void DrawOne(Driver driver, MCPSettingsDraft.Connection connection)
        {
            MCPSettingsDraft draft = driver.Data.Draft;
            MCPCaller? live = Live(connection);
            string state = StateOf(connection);
            float lineHeight = Gui.MeasureText("A").y;
            using (Gui.Horizontal(4.0f))
            {
                using (var header = Gui.Canvas("##header", new Vector2(0.0f, MCPSettingsGUI.Row)))
                {
                    header.Draw.CircleFilled(new Vector2(6.0f, MCPSettingsGUI.Row * 0.5f), 4.5f, MCPSettingsGUI.StateColor(state));
                    float x = 18.0f;
                    using (Gui.Font(FontStyle.Bold))
                    {
                        header.Draw.Text(new Vector2(x, MathF.Round((MCPSettingsGUI.Row - lineHeight) * 0.5f)), Style.Color(StyleColor.Text), connection.Name);
                        x += Gui.MeasureText(connection.Name).x + 8.0f;
                    }
                    header.Draw.Text(new Vector2(x, MathF.Round((MCPSettingsGUI.Row - lineHeight) * 0.5f)), Style.Color(StyleColor.TextDim), MCPSettingsGUI.StateLabel(state));
                }
                DrawConnectButton(driver, [connection]);
                if (MCPSettingsGUI.IconButton("##remove", Icon.Trash, "Remove this connection"))
                    AskRemove(driver, [connection]);
            }

            MCPSettingsGUI.Heading("Connection");
            if (driver.NameFor != connection.Id)
            {
                driver.Name.Text = connection.Name;
                driver.NameFor = connection.Id;
            }
            if (Gui.Field("Name", driver.Name))
                connection.Name = driver.Name.Text.Trim();
            if (draft.ConnectionNameError(connection, connection.Name) is string nameError)
                Gui.Label("  " + nameError);
            bool auto = connection.AutoConnect;
            if (Gui.Checkbox("Auto Connect", ref auto))
                connection.AutoConnect = auto;
            Gui.Tooltip("Accept this connection when the editor starts; otherwise it starts disconnected");
            string client = live is null ? "Not applied yet" : live.Client.Length == 0 ? "No client has called yet"
                : live.LastCall.Ticks > 0 ? $"{live.Client}, {live.LastCall.ToLocalTime():yyyy-MM-dd HH:mm}" : live.Client;
            Gui.PropertyLabel("Last Client", client);

            MCPSettingsGUI.Heading("Access");
            string token = connection.Token;
            Gui.PropertyLabel("Token", driver.ShowToken ? token : new string('•', 16) + " (" + token.Length + " characters)");
            using (Gui.Horizontal(4.0f))
            {
                float showWidth = ToggleButton.Measure("Show Token", null, false) + 8.0f;
                using (var toggle = Gui.Canvas("##show_token_canvas", new Vector2(showWidth, MCPSettingsGUI.Row)))
                    if (ToggleButton.Draw(toggle.Draw, "##show_token", Rect.FromXYWH(0.0f, 0.0f, showWidth, MCPSettingsGUI.Row), Icon.Eye, null, "Show Token", null,
                        "Show the token on screen", driver.ShowToken, true, ToggleDot.Check).Clicked())
                        driver.ShowToken = !driver.ShowToken;
                if (MCPSettingsGUI.Button("##copy_token", "Copy", Icon.None, "Put the token on the clipboard"))
                    Gui.SetClipboard(token);
                if (MCPSettingsGUI.Button("##new_token", "New Token...", Icon.None, "Replace the token; the client must use the new one"))
                    driver.Context.Confirm(new SettingsConfirm
                    {
                        Title = "New Token",
                        Message = $"Replace the token of {connection.Name}?",
                        Detail = "After Apply the old token stops working, and the client is disconnected until it uses the new one.",
                        YesLabel = "Replace",
                        NoLabel = "Cancel",
                        Confirm = () => connection.Token = MCPConnections.NewToken(),
                    });
            }
            string address = Commands.ListeningPort > 0 ? $"http://127.0.0.1:{Commands.ListeningPort}/mcp"
                : draft.Port > 0 ? $"http://127.0.0.1:{draft.Port}/mcp" : "No port set (see Server)";
            using (Gui.Horizontal(4.0f))
            {
                Gui.PropertyLabel("Link", address);
            }
            if (MCPSettingsGUI.Button("##copy_link", "Copy Link", Icon.Link, "Put the address on the clipboard"))
                Gui.SetClipboard(address);

            MCPSettingsGUI.Heading("Permissions");
            DrawPermissions(draft, [connection]);
        }

        private static void DrawMany(Driver driver, List<MCPSettingsDraft.Connection> selected)
        {
            MCPSettingsDraft draft = driver.Data.Draft;
            using (Gui.Horizontal(4.0f))
            {
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label($"{selected.Count} connections selected");
                Gui.FlexibleSpace();
                DrawConnectButton(driver, selected);
                if (MCPSettingsGUI.IconButton("##remove", Icon.Trash, "Remove these connections"))
                    AskRemove(driver, selected);
            }
            Gui.Label(string.Join(", ", selected.Select(c => c.Name)));
            MCPSettingsGUI.Heading("Permissions");
            DrawPermissions(draft, selected);
        }

        private static void DrawConnectButton(Driver driver, List<MCPSettingsDraft.Connection> connections)
        {
            List<MCPCaller> live = connections.Select(Live).OfType<MCPCaller>().ToList();
            bool unapplied = live.Count < connections.Count;
            if (MCPSettingsGUI.Button("##connect", "Connect", Icon.None,
                unapplied ? "Apply first: new connections start connected" : "Accept calls again (not saved; Auto Connect decides at the next start)",
                live.Any(c => !c.Accepted)))
                foreach (MCPCaller caller in live)
                    Commands.Connections?.Connect(caller);
            if (MCPSettingsGUI.Button("##disconnect", "Disconnect", Icon.None,
                "Refuse the token now, drop queued calls and cancel jobs (not saved)", live.Any(c => c.Accepted)))
                foreach (MCPCaller caller in live)
                    Commands.Connections?.Disconnect(caller);
        }

        private static void AskRemove(Driver driver, List<MCPSettingsDraft.Connection> connections)
        {
            MCPSettingsDraft draft = driver.Data.Draft;
            string names = string.Join(", ", connections.Select(c => c.Name));
            driver.Context.Confirm(new SettingsConfirm
            {
                Title = connections.Count == 1 ? "Remove Connection" : "Remove Connections",
                Message = connections.Count == 1 ? $"Remove {connections[0].Name}?" : $"Remove {connections.Count} connections?",
                Detail = (connections.Count == 1 ? string.Empty : names + ". ") + "Can't be undone after Apply.",
                YesLabel = "Remove",
                NoLabel = "Cancel",
                Confirm = () =>
                {
                    foreach (MCPSettingsDraft.Connection connection in connections)
                        draft.Connections.Remove(connection);
                    driver.Selected.Clear();
                },
            });
        }

        // The profile as radio cells (built-ins, added profiles, Custom), then one Allow/Ask/Deny row per kind of
        // command, editable when the profile is Custom.
        private static void DrawPermissions(MCPSettingsDraft draft, List<MCPSettingsDraft.Connection> connections)
        {
            List<string> choices = draft.ProfileNames.Append(MCPSettingsDraft.Custom).ToList();
            string? common = connections.Select(c => c.Profile).Distinct().Count() == 1 ? connections[0].Profile : null;
            int clicked = MCPSettingsGUI.Radio("##profile", choices, common is null ? -1 : choices.IndexOf(common), true);
            if (clicked >= 0)
                foreach (MCPSettingsDraft.Connection connection in connections)
                {
                    if (choices[clicked] == MCPSettingsDraft.Custom && connection.Profile != MCPSettingsDraft.Custom)
                        connection.Permissions = (Permission[])draft.PermissionsOf(connection).Clone();
                    connection.Profile = choices[clicked];
                }
            if (connections.Count == 1 && draft.ProfileError(connections[0]) is string error)
                Gui.Label(error);
            if (connections.Count != 1)
                return;
            MCPSettingsDraft.Connection one = connections[0];
            bool custom = one.Profile == MCPSettingsDraft.Custom;
            Permission[] permissions = draft.PermissionsOf(one);
            float rowHeight = MCPSettingsGUI.Row + 4.0f;
            float textY = MathF.Round((rowHeight - Gui.MeasureText("A").y) * 0.5f);
            float labelWidth = MathF.Max(Gui.AvailableSize.x * 0.4f, 92.0f) - 6.0f;
            Gui.Space(2.0f);
            for (int kind = 0; kind < MCPSettingsDraft.Kinds.Length; kind++)
            {
                using (Gui.Id(kind))
                using (Gui.Horizontal(6.0f))
                {
                    using (var label = Gui.Canvas("##label", new Vector2(labelWidth, rowHeight)))
                        label.Draw.Text(new Vector2(0.0f, textY), Style.Color(custom ? StyleColor.Text : StyleColor.TextDim), MCPSettingsDraft.KindLabels[kind]);
                    int choice = MCPSettingsGUI.Radio("##perm", MCPSettingsGUI.PermissionLabels, (int)permissions[kind], custom, 0.0f, 52.0f);
                    if (choice >= 0 && custom)
                        one.Permissions[kind] = (Permission)choice;
                }
            }
            if (!custom)
                Gui.Label("Choose Custom to set these one by one.");
        }
    }
}
