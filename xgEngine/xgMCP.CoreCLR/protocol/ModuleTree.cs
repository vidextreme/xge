// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

namespace xg.mcp
{
    public sealed record ModuleRow(string Id, uint Number, string? Parent, string? Group, bool Paused);

    // A snapshot of the script module tree and the rules for changing it and sending messages through it.
    public sealed class ModuleTree
    {
        public const string Project = "game.project";

        private static readonly string[] _routes = ["direct", "children", "parents", "siblings", "all"];

        private readonly List<ModuleRow> _rows;
        private readonly string _self;

        // self: the module that runs the server.
        public ModuleTree(IEnumerable<ModuleRow> rows, string self)
        {
            _rows = rows.ToList();
            _self = self;
        }

        public IReadOnlyList<ModuleRow> Rows => _rows;

        public ModuleRow? Find(string id) => _rows.FirstOrDefault(r => r.Id == id);

        public ModuleRow Get(string? id) => id is null
            ? throw new MCPException("module is missing.")
            : Find(id) ?? throw new MCPException($"There is no module {id}. Use hsm_get to list them.");

        // Nearest first.
        public List<ModuleRow> Ancestors(string id)
        {
            List<ModuleRow> result = new();
            for (ModuleRow? row = Find(id); row?.Parent is { } parent && result.Count <= _rows.Count && Find(parent) is { } next; row = next)
                result.Add(next);
            return result;
        }

        // The module and everything below it, parents first.
        public List<ModuleRow> Subtree(string id)
        {
            List<ModuleRow> result = new() { Get(id) };
            for (int i = 0; i < result.Count && result.Count <= _rows.Count; i++)
                result.AddRange(_rows.Where(r => r.Parent == result[i].Id && !result.Contains(r)));
            return result;
        }

        // Throws when the module can't be paused, stepped or removed.
        public ModuleRow Changeable(string? id)
        {
            ModuleRow row = Get(id);
            if (row.Id == _self || Ancestors(_self).Contains(row))
                throw new MCPException($"{row.Id} can't be changed: the server runs in it or below it.");
            if (row.Id == Project || Ancestors(Project).Contains(row))
                throw new MCPException($"{row.Id} can't be changed here. Use play and scripts_build for the project's scripts.");
            return row;
        }

        // Throws when a module with this id can't be added below parent.
        public ModuleRow ParentFor(string id, string? parent)
        {
            if (id.Length is 0 or > 64 || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-')))
                throw new MCPException("A module id has 1 to 64 letters, digits, dots, dashes or underscores.");
            if (Find(id) is not null)
                throw new MCPException($"There already is a module {id}.");
            ModuleRow row = Get(parent ?? "game.kernel");
            if (row.Id == Project || Ancestors(row.Id).Any(a => a.Id == Project))
                throw new MCPException($"Modules can't be added below {Project}: they would be removed when its scripts reload.");
            if (row.Id == _self || Ancestors(row.Id).Any(a => a.Id == _self))
                throw new MCPException($"Modules can't be added below {_self}.");
            return row;
        }

        // Checks the file name of a module DLL; the engine's own DLLs aren't modules to add.
        public static string FileName(string? file)
        {
            if (file is null)
                throw new MCPException("file is missing.");
            if (file.IndexOfAny(['/', '\\', ':']) >= 0 || !file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || file.Any(char.IsControl))
                throw new MCPException("file must be the name of a .dll in gameroot/bin, without a folder.");
            if (file.StartsWith("xg", StringComparison.OrdinalIgnoreCase) || file.StartsWith("SDL", StringComparison.OrdinalIgnoreCase))
                throw new MCPException($"{file} belongs to the engine and can't be added.");
            return file;
        }

        // Who gets a message. Like the engine's routes: children includes the named module, the sender never gets its own.
        public List<ModuleRow> Recipients(string route, string? id)
        {
            if (!_routes.Contains(route))
                throw new MCPException($"Unknown route. Expected: {string.Join(", ", _routes)}.");
            if (route == "all" && id is not null)
                throw new MCPException("The route all takes no module.");
            IEnumerable<ModuleRow> found = route switch
            {
                "direct" => [Get(id)],
                "children" => Subtree(Get(id).Id),
                "parents" => Ancestors(Get(id).Id),
                "siblings" => Get(id) is { } one ? _rows.Where(r => r.Parent is not null && r.Parent == one.Parent && r.Id != one.Id) : [],
                _ => _rows,
            };
            return found.Where(r => r.Id != _self).ToList();
        }
    }
}
