// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Security.Cryptography;
using System.Text;

namespace xg.editor
{
    // kit-assets.json, embedded in a kit assembly with its assets: every embedded file, its GUID and hash.
    public sealed class KitAssetManifest
    {
        public string Kit { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public string Assembly { get; set; } = string.Empty;
        public KitPlatform Platform { get; set; }
        public List<KitAssetFile> Files { get; set; } = new();

        public static KitAssetManifest Parse(string json) => KitJSON.Deserialize<KitAssetManifest>(json) ?? new KitAssetManifest();
        public string ToJSON() => KitJSON.Serialize(this);
    }

    public sealed class KitAssetFile
    {
        // Relative to the assembly's include folder, '/' separated ("Materials/Rain.xcm").
        public string Path { get; set; } = string.Empty;
        public string Guid { get; set; } = string.Empty;
        public string Hash { get; set; } = string.Empty;
    }

    // GUIDs for kit files that have no .xmd: the same kit and path always give the same GUID (UUIDv5-style over SHA-1),
    // so references made on one machine resolve on another.
    public static class KitGuids
    {
        private static readonly byte[] _namespace = System.Guid.Parse("6f1c7a52-0b8e-4d0e-9b6a-3c0e5b8f2a11").ToByteArray();

        public static string Derive(string kitId, string path)
        {
            string key = kitId.Trim().ToLowerInvariant() + "/" + path.Replace('\\', '/').Trim('/').ToLowerInvariant();
            byte[] name = Encoding.UTF8.GetBytes(key);
            byte[] input = new byte[_namespace.Length + name.Length];
            _namespace.CopyTo(input, 0);
            name.CopyTo(input, _namespace.Length);
            byte[] hash = SHA1.HashData(input);
            hash[6] = (byte)((hash[6] & 0x0F) | 0x50);
            hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
            return Convert.ToHexStringLower(hash, 0, 16);
        }

        public static string Hash(byte[] data) => Convert.ToHexStringLower(SHA1.HashData(data));

        public static string? HashFile(string path)
        {
            try
            {
                using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return Convert.ToHexStringLower(SHA1.HashData(stream));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    public enum KitCopyStatus
    {
        // The copy is the file the kit had when it was copied, and the kit still has that file.
        Unchanged,
        // Edited in Assets; the kit's file is unchanged.
        Edited,
        // The kit updated the file; the copy is unchanged (Update Copy).
        KitChanged,
        // Both changed since the copy (Compare).
        BothChanged,
        // The copy was deleted from Assets (the kit's file shows again).
        Missing,
    }

    public static class KitCopies
    {
        public static KitCopyStatus Evaluate(string copiedHash, string? copyHash, string? kitHash)
        {
            if (copyHash is null)
                return KitCopyStatus.Missing;
            bool edited = !string.Equals(copiedHash, copyHash, StringComparison.OrdinalIgnoreCase);
            bool kitChanged = kitHash is not null && !string.Equals(copiedHash, kitHash, StringComparison.OrdinalIgnoreCase);
            return (edited, kitChanged) switch
            {
                (false, false) => KitCopyStatus.Unchanged,
                (true, false) => KitCopyStatus.Edited,
                (false, true) => KitCopyStatus.KitChanged,
                _ => KitCopyStatus.BothChanged,
            };
        }

        public static string Label(KitCopyStatus status) => status switch
        {
            KitCopyStatus.Unchanged => "Copied, unchanged",
            KitCopyStatus.Edited => "Edited in Assets",
            KitCopyStatus.KitChanged => "Update available",
            KitCopyStatus.BothChanged => "Edited, kit changed too",
            _ => "Copy deleted",
        };

        // Where Copy puts a kit file: under the kit's mount, or Assets/Kits/<kit>.
        public static string TargetOf(string kitName, string? mount, string path)
        {
            string root = string.IsNullOrWhiteSpace(mount) ? "Assets/Kits/" + kitName : mount.Replace('\\', '/').Trim().TrimEnd('/');
            if (!root.StartsWith("Assets", StringComparison.OrdinalIgnoreCase))
                root = "Assets/" + root.TrimStart('/');
            return root + "/" + path.Replace('\\', '/').TrimStart('/');
        }
    }

    public enum KitConflictKind
    {
        // A kit file's copy target already exists in Assets and isn't the kit's copy: Assets wins, Copy is refused.
        PathTaken,
        // The same GUID in Assets and a kit: the Assets file keeps it and the kit file is hidden.
        GuidInAssets,
        // The same GUID in two kits: the later kit isn't activated.
        GuidInKits,
    }

    public sealed record KitConflict(KitConflictKind Kind, string Kit, string Path, string Other, string Message);

    // The conflict rules: Assets wins over kits, and the first kit (registry order) wins over later ones.
    public static class KitConflicts
    {
        public static List<KitConflict> Find(IReadOnlyList<(string Kit, string Path, string Guid, string CopyTarget)> kitFiles,
            Func<string, string?> assetsPathOfGuid, Func<string, bool> assetExists, Func<string, string, bool> isCopyOf)
        {
            List<KitConflict> conflicts = new();
            Dictionary<string, (string Kit, string Path)> seen = new(StringComparer.OrdinalIgnoreCase);
            HashSet<string> blocked = new(StringComparer.OrdinalIgnoreCase);
            foreach ((string kit, string path, string guid, string target) in kitFiles)
            {
                if (blocked.Contains(kit))
                    continue;
                if (seen.TryGetValue(guid, out var first) && !string.Equals(first.Kit, kit, StringComparison.OrdinalIgnoreCase))
                {
                    conflicts.Add(new KitConflict(KitConflictKind.GuidInKits, kit, path, first.Kit + "/" + first.Path,
                        $"{kit}/{path} has the GUID of {first.Kit}/{first.Path}; {kit} isn't activated"));
                    blocked.Add(kit);
                    continue;
                }
                seen[guid] = (kit, path);
                if (assetsPathOfGuid(guid) is string assetPath && !isCopyOf(kit, path))
                    conflicts.Add(new KitConflict(KitConflictKind.GuidInAssets, kit, path, assetPath,
                        $"{assetPath} has the GUID of {kit}/{path}; the Assets file wins"));
                else if (assetExists(target) && !isCopyOf(kit, path))
                    conflicts.Add(new KitConflict(KitConflictKind.PathTaken, kit, path, target,
                        $"{target} already exists; Copy of {kit}/{path} would replace it"));
            }
            return conflicts;
        }

        // The kits that may be activated after the conflicts above.
        public static HashSet<string> Blocked(IEnumerable<KitConflict> conflicts) =>
            new(conflicts.Where(c => c.Kind == KitConflictKind.GuidInKits).Select(c => c.Kit), StringComparer.OrdinalIgnoreCase);
    }
}
