// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // Undo for what changes the project's files at once, without a draft: creating, renaming and overwriting assets. An
    // undo never throws work away: when a file was changed since, it is left as it is and the Console says so.
    public static class AssetUndo
    {
        private sealed record Stored(byte[] Content, byte[]? Meta);

        // What an overwritten asset held: the file's JSON for one with an embedded meta, else the importer's settings.
        private sealed record Settings(string Text, string Print);

        // One entry for everything done until Dispose.
        public static IDisposable? Group(string label) => SceneUndo.System?.Group(label);

        public static void Record(string label, string display, Action undo, Action redo)
        {
            if (SceneUndo.System is not { } system)
                return;
            using (system.Group(label))
                system.AddStep(new DelegateUndoStep(new UndoScope(UndoScopeKind.Asset, "file:" + display, display), undo, redo));
        }

        // Call after an asset or a folder was created. Undo removes it, redo brings it back with its GUID.
        public static void Created(string path, string? label = null)
        {
            if (ProjectService.Assets is not { } assets)
                return;
            path = AssetIndex.Normalize(path);
            string name = NameOf(path);
            label ??= $"Create {AssetNames.DisplayName(path)}";
            if (Directory.Exists(assets.FullPath(path)))
            {
                Record(label, $"Folder: {name}", () => RemoveFolder(path), () => Check(Open().CreateFolder(FolderOf(path), name, out _)));
                return;
            }
            if (!System.IO.File.Exists(assets.FullPath(path)))
                return;
            string? print = PrintOf(assets.FullPath(path));
            Stored? removed = null;
            Record(label, $"Asset: {AssetNames.DisplayName(path)}", () => removed = Remove(path, print), () =>
            {
                if (removed is not null)
                    PutBack(path, removed);
            });
        }

        // AssetDatabase.CreateFolder as an entry.
        public static string? CreateFolder(string parent, string name, out string path)
        {
            string? error = Open().CreateFolder(parent, name, out path);
            if (error is null)
                Created(path);
            return error;
        }

        // AssetDatabase.Rename as an entry.
        public static string? Rename(string path, string name)
        {
            path = AssetIndex.Normalize(path);
            name = name.Trim();
            string before = NameOf(path), parent = FolderOf(path);
            if (Open().Rename(path, name) is string error)
                return error;
            if (before != name)
                Record($"Rename {before} to {name}", $"Asset: {name}", () => Check(Open().Rename(parent + "/" + name, before)), () => Check(Open().Rename(path, name)));
            return null;
        }

        // Runs something that writes over an asset's file or its import settings, as an entry.
        public static T Overwrite<T>(string label, string path, Func<T> write)
        {
            path = AssetIndex.Normalize(path);
            Settings? before = Read(path);
            T result = write();
            Settings? after = Read(path);
            if (before is not null && after is not null && before.Print != after.Print)
                Record(label, $"Asset: {AssetNames.DisplayName(path)}", () => Write(path, after, before), () => Write(path, before, after));
            return result;
        }

        // Runs something that writes a project file outside Assets (a settings file) at once, as an entry. changed runs
        // after undo or redo wrote it.
        public static void File(string label, string path, Action write, Action? changed = null)
        {
            string? before = ReadText(path);
            write();
            string? after = ReadText(path);
            if (before == after)
                return;
            Record(label, $"File: {Path.GetFileName(path)}", () => WriteText(path, after, before, changed), () => WriteText(path, before, after, changed));
        }

        private static string? ReadText(string path) => System.IO.File.Exists(path) ? JSONFile.ReadShared(path) : null;

        private static void WriteText(string path, string? expected, string? wanted, Action? changed)
        {
            if (ReadText(path) != expected)
                throw new InvalidOperationException($"{Path.GetFileName(path)} was changed since, so it stays as it is");
            if (wanted is null)
                System.IO.File.Delete(path);
            else
                JSONFile.WriteText(path, wanted);
            changed?.Invoke();
        }

        private static AssetDatabase Open() => ProjectService.Assets ?? throw new InvalidOperationException("no project is open");

        private static void Check(string? error)
        {
            if (error is not null)
                throw new InvalidOperationException(error);
        }

        private static string NameOf(string path) => path[(path.LastIndexOf('/') + 1)..];

        private static string FolderOf(string path) => path.LastIndexOf('/') is > 0 and int slash ? path[..slash] : AssetIndex.RootFolder;

        private static void RemoveFolder(string path)
        {
            string full = Open().FullPath(path);
            if (!Directory.Exists(full))
                return;
            if (Directory.EnumerateFileSystemEntries(full).Any())
                throw new InvalidOperationException($"{path} isn't empty any more, so it stays");
            Directory.Delete(full);
            Open().Refresh();
        }

        private static Stored? Remove(string path, string? print)
        {
            AssetDatabase assets = Open();
            string full = assets.FullPath(path), meta = AssetMeta.PathFor(full);
            if (!System.IO.File.Exists(full))
                return null;
            if (PrintOf(full) != print || AssetDrafts.Unsaved(path) is not null)
                throw new InvalidOperationException($"{path} was changed after it was created, so it stays");
            Stored stored = new(System.IO.File.ReadAllBytes(full), System.IO.File.Exists(meta) ? System.IO.File.ReadAllBytes(meta) : null);
            System.IO.File.Delete(full);
            if (stored.Meta is not null)
                System.IO.File.Delete(meta);
            Changed(path, false);
            return stored;
        }

        private static void PutBack(string path, Stored stored)
        {
            string full = Open().FullPath(path);
            if (System.IO.File.Exists(full))
                throw new InvalidOperationException($"{path} already exists");
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            if (stored.Meta is not null)
                System.IO.File.WriteAllBytes(AssetMeta.PathFor(full), stored.Meta);
            System.IO.File.WriteAllBytes(full, stored.Content);
            Changed(path, true);
        }

        private static Settings? Read(string path)
        {
            string full = Open().FullPath(path);
            string file = AssetMetaStore.IsEmbedded(full) ? full : AssetMeta.PathFor(full);
            if (!System.IO.File.Exists(file) || JsonNode.Parse(JSONFile.ReadShared(file)) is not JsonObject root)
                return null;
            string text = AssetMetaStore.IsEmbedded(full) ? root.ToJsonString() : root["importer"]?.ToJsonString() ?? "null";
            root.Remove(AssetMetaStore.EmbeddedKey);
            return new Settings(text, AssetMetaStore.IsEmbedded(full) ? root.ToJsonString() : text);
        }

        private static void Write(string path, Settings expected, Settings wanted)
        {
            string full = Open().FullPath(path);
            if (Read(path) is not { } now || now.Print != expected.Print)
                throw new InvalidOperationException($"{path} was changed since, so it stays as it is");
            bool embedded = AssetMetaStore.IsEmbedded(full);
            string file = embedded ? full : AssetMeta.PathFor(full);
            JsonObject root = JsonNode.Parse(JSONFile.ReadShared(file))!.AsObject();
            JsonObject result;
            if (embedded)
            {
                JsonObject block = (root[AssetMetaStore.EmbeddedKey] as JsonObject)?.DeepClone().AsObject() ?? new JsonObject();
                result = AssetMetaStore.WithBlock(JsonNode.Parse(wanted.Text)!.AsObject(), block);
            }
            else
            {
                root["importer"] = JsonNode.Parse(wanted.Text);
                result = root;
            }
            JSONFile.WriteText(file, result.ToJsonString(JSONFile.Options) + "\r\n");
            Changed(path, true);
        }

        private static void Changed(string path, bool exists)
        {
            AssetDatabase assets = Open();
            string? guid = assets.GuidOf(path);
            if (exists)
                assets.RequestBuild(path);
            else
                assets.Refresh();
            if (PrefabAsset.IsPrefab(path) && (assets.GuidOf(path) ?? guid) is { } prefab)
                PrefabCache.Invalidate(prefab);
            if (exists)
                AssetDrafts.Saved(path);
        }

        // The content without the embedded meta, which the asset database writes too.
        private static string? PrintOf(string full)
        {
            if (!AssetMetaStore.IsEmbedded(full))
                return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.IO.File.ReadAllBytes(full)));
            try
            {
                JsonObject root = JsonNode.Parse(System.IO.File.ReadAllText(full))!.AsObject();
                root.Remove(AssetMetaStore.EmbeddedKey);
                return root.ToJsonString();
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }
}
