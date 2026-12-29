// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // A driver that edits a draft of one asset file. Its edits are undone through IUndoDraft while it is open.
    public interface IAssetDriver : IToolDriver, IUndoDraft
    {
        string Path { get; }

        // Reads the saved asset again, dropping the draft.
        void Reload();
    }

    // The asset drivers that are open anywhere (editor panels, Inspectors, batch code), so a save in one reaches the
    // others: a driver without unsaved changes reloads, and one with them keeps its draft with a warning. Main thread only.
    public static class AssetDrafts
    {
        private static readonly List<WeakReference<IAssetDriver>> _drivers = new();

        // Every open driver (asset editors and inspector tools), oldest first.
        public static IReadOnlyList<IAssetDriver> All => Open();

        public static void Add(IAssetDriver driver)
        {
            _drivers.Add(new WeakReference<IAssetDriver>(driver));
            UndoDrafts.Add(driver);
        }

        public static void Remove(IAssetDriver driver)
        {
            _drivers.RemoveAll(r => !r.TryGetTarget(out IAssetDriver? open) || ReferenceEquals(open, driver));
            UndoDrafts.Remove(driver);
        }

        // Takes the drafts of an asset as they are now for known to undo, after something other than an edit of theirs
        // changed them (its tags written at once).
        public static void Settle(string path)
        {
            foreach (IUndoDraft draft in UndoDrafts.All)
                if (draft is IAssetDriver driver ? IsSame(driver.Path, path) : draft is IUnsavedDraft unsaved && IsSame(unsaved.Path, path))
                    UndoDrafts.Settle(draft);
        }

        // The first asset with unsaved changes among this asset or, for a folder, the assets in it; null when there is none.
        public static string? Unsaved(string path) =>
            Open().FirstOrDefault(d => (IsSame(d.Path, path) || d.Path.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase)) && d.HasPendingChanges)?.Path;

        // Whether a driver other than this one has unsaved changes of the asset.
        public static bool UnsavedElsewhere(string path, IAssetDriver driver) =>
            Open().Any(d => !ReferenceEquals(d, driver) && IsSame(d.Path, path) && d.HasPendingChanges);

        // Call after an asset was written; source is the driver that wrote it, or null.
        public static void Saved(string path, IAssetDriver? source = null)
        {
            foreach (IAssetDriver driver in Open())
            {
                if (ReferenceEquals(driver, source) || !IsSame(driver.Path, path))
                    continue;
                if (driver.HasPendingChanges)
                    Debug.LogWarning($"[Assets] {path} was saved, but it also has unsaved changes in another view. Saving those replaces what was saved now.");
                else
                {
                    driver.Reload();
                    UndoDrafts.Settle(driver);
                }
            }
        }

        private static List<IAssetDriver> Open()
        {
            List<IAssetDriver> open = new();
            _drivers.RemoveAll(reference =>
            {
                if (!reference.TryGetTarget(out IAssetDriver? driver))
                    return true;
                open.Add(driver);
                return false;
            });
            return open;
        }

        private static bool IsSame(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }
}
