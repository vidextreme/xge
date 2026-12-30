// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;

namespace xgEditor.CoreCLR
{
    // A draft of one file outside AssetDrafts (inspector tools without a shared editor, the Prefab Editor). Its edits are
    // undone through IUndoDraft while it is open.
    public interface IUnsavedDraft : IUndoDraft
    {
        string Path { get; }
        bool HasPendingChanges { get; }
        void Apply();
    }

    // Everything in the editor that would be lost on exit: scenes, asset drafts, Project Settings pages, the audio mixer
    // and events, build profiles and the Kits panel's edits. Main thread only.
    public static class UnsavedChanges
    {
        public sealed record Item(string Name, Func<bool> IsUnsaved, Action Save);

        private static readonly List<WeakReference<IUnsavedDraft>> _drafts = new();

        public static void Add(IUnsavedDraft draft)
        {
            _drafts.Add(new WeakReference<IUnsavedDraft>(draft));
            UndoDrafts.Add(draft);
        }

        public static void Remove(IUnsavedDraft draft)
        {
            _drafts.RemoveAll(r => !r.TryGetTarget(out IUnsavedDraft? open) || ReferenceEquals(open, draft));
            UndoDrafts.Remove(draft);
        }

        // Checks the scenes now instead of at their next dirty check. Play mode keeps the state from before it started.
        public static void Refresh()
        {
            if (PlayMode.IsActive)
                return;
            foreach (EditorScene scene in SceneManager.Scenes)
                SceneManager.Touch(scene);
            SceneManager.Update();
        }

        public static List<Item> Collect()
        {
            List<Item> items = new();
            foreach (EditorScene scene in SceneManager.Scenes)
                Add(items, scene.Name, () => scene.IsDirty, () =>
                {
                    if (scene.Path is not null)
                        SceneManager.Save(scene);
                });
            foreach (IAssetDriver driver in AssetDrafts.All)
                Add(items, FileName(driver.Path), () => driver.HasPendingChanges, driver.Apply);
            foreach (WeakReference<IUnsavedDraft> reference in _drafts)
                if (reference.TryGetTarget(out IUnsavedDraft? draft))
                    Add(items, FileName(draft.Path), () => draft.HasPendingChanges, draft.Apply);
            Add(items, "Project Settings", () => ProjectSettingsDialog.HasUnsavedPages, ProjectSettingsDialog.ApplyAll);
            Add(items, "Audio Mixer", () => AudioMixerDriver.Shared.HasPendingChanges, () => Report("AudioMixer", AudioMixerDriver.Shared.Save()));
            Add(items, "Dispatch Graph", () => DispatchGraphDriver.Shared.HasPendingChanges, () => Report("DispatchGraph", DispatchGraphDriver.Shared.Save()));
            Add(items, "Audio Events", () => AudioEventsDriver.Shared.HasPendingChanges, () =>
            {
                foreach (string error in AudioEventsDriver.Shared.Save())
                    Report("AudioEvents", error);
            });
            foreach (BuildProfileStore.Entry entry in BuildProfiles.Current?.Entries.ToList() ?? new())
                Add(items, entry.Profile.Name, () => entry.HasChanges, () => BuildProfiles.Save(entry));
            foreach (KitsPanel kits in ImUI.RegisteredPanels.OfType<KitsPanel>().ToList())
                Add(items, "Kits", () => kits.IsDirty, kits.Apply);
            return items;
        }

        // Saves the items that still have changes; one that fails is reported and stays unsaved.
        public static void SaveAll(IEnumerable<Item> items)
        {
            foreach (Item item in items)
            {
                try
                {
                    if (item.IsUnsaved())
                        item.Save();
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }
            }
        }

        private static void Add(List<Item> items, string name, Func<bool> isUnsaved, Action save)
        {
            try
            {
                if (isUnsaved())
                    items.Add(new Item(name, isUnsaved, save));
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
        }

        private static void Report(string source, string? error)
        {
            if (error is not null)
                Debug.LogWarning($"[{source}] Not saved: {error}");
        }

        private static string FileName(string path) => path[(path.LastIndexOf('/') + 1)..];
    }

    // Asks before the editor closes with unsaved changes. The main window holds its close requests (the window button,
    // Alt+F4, File > Exit) once the shell draws; ScriptRuntime.RequestQuit still closes at once.
    internal static class ExitGuard
    {
        private const int DetailLength = 46;
        private const int SettleFrames = 2;

        private static bool _installed;
        private static int _saveIn;
        private static ConfirmRequest? _asked;

        // Called by the shell's toolbar, which also draws the dialogs.
        public static void OnGUI()
        {
            if (_installed)
                return;
            _installed = true;
            MainWindow.HoldCloseRequests(true);
        }

        public static void Update()
        {
            if (!_installed)
                return;
            if (_saveIn > 0 && !PlayMode.IsActive && --_saveIn == 0)
                SaveAndExit();
            if (!MainWindow.TakeCloseRequest() || (_asked is not null && ConfirmDialog.Current == _asked))
                return;
            UnsavedChanges.Refresh();
            List<UnsavedChanges.Item> unsaved = UnsavedChanges.Collect();
            if (unsaved.Count == 0)
                Exit();
            else
                Ask(unsaved, false);
        }

        public static void Shutdown()
        {
            if (_installed)
                MainWindow.HoldCloseRequests(false);
            _installed = false;
        }

        private static void Exit() => ScriptRuntime.RequestQuit();

        private static void Ask(List<UnsavedChanges.Item> unsaved, bool failed)
        {
            string[] names = unsaved.Select(i => i.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            string what = names.Length == 1 ? names[0] : $"{names.Length} items";
            _asked = new ConfirmRequest
            {
                Title = failed ? "Not Everything Was Saved" : "Unsaved Changes",
                Message = failed ? $"{what} couldn't be saved (see the Console)." : $"{what} {(names.Length == 1 ? "has" : "have")} unsaved changes.",
                Detail = names.Length > 1 ? Shorten(names) : failed ? "Try again, or discard the changes and exit?" : "Save before exiting?",
                YesLabel = "Save",
                AltLabel = "Discard",
                NoLabel = "Cancel",
                Confirm = Save,
                Alt = Exit,
            };
            Debug.Log($"[Exit] {(failed ? "Not saved" : "Unsaved")}: {string.Join(", ", names)}");
            MainWindow.BringToFront();
            ConfirmDialog.Open(_asked);
        }

        private static void Save()
        {
            PlayMode.Stop();
            _saveIn = SettleFrames;
        }

        // A scene without a file asks where to save it, then this runs again.
        private static void SaveAndExit()
        {
            UnsavedChanges.Refresh();
            UnsavedChanges.SaveAll(UnsavedChanges.Collect());
            if (SceneManager.Scenes.FirstOrDefault(s => s.IsDirty && s.Path is null) is { } untitled)
            {
                SceneDialogs.OpenSaveAs(untitled, SaveAndExit);
                return;
            }
            List<UnsavedChanges.Item> left = UnsavedChanges.Collect();
            if (left.Count == 0)
                Exit();
            else
                Ask(left, true);
        }

        private static string Shorten(string[] names)
        {
            string text = names[0];
            for (int i = 1; i < names.Length; i++)
            {
                if (text.Length + names[i].Length + 2 > DetailLength)
                    return $"{text} and {names.Length - i} more";
                text += ", " + names[i];
            }
            return text;
        }
    }
}
