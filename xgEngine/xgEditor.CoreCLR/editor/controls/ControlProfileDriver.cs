// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // One .xcc control profile being edited: the saved asset and the draft, synced with its enum on load (new IDs get
    // their [Bind] defaults, renamed ones follow [ControlFormer], removed ones stay as orphans). Apply writes the file and
    // queues a build. No UI.
    public sealed class ControlProfileDriver : IAssetDriver
    {
        public ControlProfileDriver(string path)
        {
            Path = path;
            Tags = new TagDraft(() => Path);
            Load();
            AssetDrafts.Add(this);
        }

        public string Path { get; private set; }
        public string? Error { get; private set; }
        public ControlProfileAsset Saved { get; private set; } = new();
        public ControlProfileAsset Draft { get; private set; } = new();
        public ControlEnumInfo? Enum { get; private set; }
        public ControlSyncResult? LastSync { get; private set; }
        public int DraftVersion { get; private set; }

        public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
        public string? Guid => ProjectService.Assets?.GuidOf(Path);
        public bool HasPendingChanges => !Draft.SameAs(Saved) || Tags.IsDirty;

        // Unsaved edits to the asset's user tags.
        public TagDraft Tags { get; }
        public string EnumName => Draft.Data.EnumName;

        public void Load()
        {
            Error = null;
            if (ProjectService.Assets is not { } assets)
            {
                Error = "No project is open.";
                return;
            }
            try
            {
                Saved = ControlProfileAsset.Read(assets.FullPath(Path));
                Draft = Saved.Clone();
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
            {
                Error = $"This control profile can't be read: {e.Message}";
                Saved = new ControlProfileAsset();
                Draft = new ControlProfileAsset();
            }
            SyncWithEnum();
            Changed();
        }

        // Finds the enum again (after a script reload) and brings the draft in line with it.
        public void SyncWithEnum()
        {
            Enum = ControlEnums.Find(Draft.Data.EnumName);
            LastSync = Enum is null || Error is not null ? null : ControlProfileAsset.Sync(Draft.Data, Enum.Members);
            if (LastSync is { Changed: true })
                Debug.Log($"[Controls] {Path}: synced with {Enum!.Name} ({LastSync.Added.Count} added, {LastSync.Renamed.Count} renamed)");
        }

        public void Changed() => DraftVersion++;

        // The control IDs in enum order, then the orphans in file order.
        public List<string> ControlNames()
        {
            List<string> names = new();
            if (Enum is not null)
                names.AddRange(Enum.Members.Select(m => m.Name));
            foreach (var pair in Draft.Data.Controls)
                if (!names.Contains(pair.Key))
                    names.Add(pair.Key);
            return names;
        }

        public bool IsOrphan(string control) => Enum is not null && Enum.Members.All(m => m.Name != control);

        public ControlEntry? Entry(string control) => Draft.Data.Find(control);

        // True when the binding matches one of the ID's [Bind] defaults.
        public bool IsDefault(string control, ControlBinding binding)
        {
            if (Enum?.Members.FirstOrDefault(m => m.Name == control) is not ControlMember member)
                return false;
            return member.Defaults.Any(path => ControlBinding.FromPath(path).SameAs(binding));
        }

        public List<string> Problems() => ControlProfileAsset.Problems(Draft.Data, Enum?.Members);

        public ControlBinding AddBinding(string control, ControlBinding binding)
        {
            Draft.Data.GetOrAdd(control).Bindings.Add(binding);
            Changed();
            return binding;
        }

        public ControlBinding AddComposite(string control, bool twoD)
        {
            string[] parts = twoD ? ControlPath.Composite2DParts : ControlPath.Composite1DParts;
            return AddBinding(control, new ControlBinding
            {
                Type = twoD ? ControlBindingType.Composite2D : ControlBindingType.Composite1D,
                Parts = Enumerable.Repeat(string.Empty, parts.Length).ToArray(),
                Scheme = ControlScheme.Any,
            });
        }

        public void RemoveBinding(string control, int index)
        {
            if (Entry(control) is not ControlEntry entry || index < 0 || index >= entry.Bindings.Count)
                return;
            entry.Bindings.RemoveAt(index);
            Changed();
        }

        public void MoveBinding(string control, int index, int offset)
        {
            if (Entry(control) is not ControlEntry entry || index < 0 || index >= entry.Bindings.Count)
                return;
            int target = Math.Clamp(index + offset, 0, entry.Bindings.Count - 1);
            if (target == index)
                return;
            ControlBinding binding = entry.Bindings[index];
            entry.Bindings.RemoveAt(index);
            entry.Bindings.Insert(target, binding);
            Changed();
        }

        // Inserts a copy of binding at index (clamped; the end when index is out of range) and returns the copy's index.
        public int InsertBinding(string control, int index, ControlBinding binding)
        {
            List<ControlBinding> bindings = Draft.Data.GetOrAdd(control).Bindings;
            int at = index < 0 || index > bindings.Count ? bindings.Count : index;
            bindings.Insert(at, binding.Clone());
            Changed();
            return at;
        }

        public int DuplicateBinding(string control, int index) =>
            Entry(control) is ControlEntry entry && index >= 0 && index < entry.Bindings.Count ? InsertBinding(control, index + 1, entry.Bindings[index]) : -1;

        // Moves a binding to the end of another control's list.
        public void MoveBindingTo(string control, int index, string target)
        {
            if (target == control || Entry(control) is not ControlEntry entry || index < 0 || index >= entry.Bindings.Count)
                return;
            ControlBinding binding = entry.Bindings[index];
            entry.Bindings.RemoveAt(index);
            Draft.Data.GetOrAdd(target).Bindings.Add(binding);
            Changed();
        }

        // The control's [Bind] defaults, empty when the enum gives none.
        public IReadOnlyList<string> DefaultsOf(string control) =>
            Enum?.Members.FirstOrDefault(m => m.Name == control)?.Defaults ?? Array.Empty<string>();

        // Replaces the control's bindings with its [Bind] defaults.
        public void ResetToDefaults(string control)
        {
            IReadOnlyList<string> defaults = DefaultsOf(control);
            if (defaults.Count == 0)
                return;
            List<ControlBinding> bindings = Draft.Data.GetOrAdd(control).Bindings;
            bindings.Clear();
            bindings.AddRange(defaults.Select(ControlBinding.FromPath));
            Changed();
        }

        public void Edit(string control, int index, Action<ControlBinding> edit)
        {
            if (Entry(control) is not ControlEntry entry || index < 0 || index >= entry.Bindings.Count)
                return;
            edit(entry.Bindings[index]);
            Changed();
        }

        public void RemoveControl(string control)
        {
            if (Draft.Data.Controls.RemoveAll(p => p.Key == control) > 0)
                Changed();
        }

        // Points the profile at another enum: entries whose names match stay, new IDs are added, the rest become orphans.
        public void ChangeEnum(ControlEnumInfo controls)
        {
            Draft.Data.EnumName = controls.FullName;
            SyncWithEnum();
            Changed();
            Debug.Log($"[Controls] {Path} now uses {controls.FullName}");
        }

        public void Apply()
        {
            Tags.Apply();
            if (!Draft.SameAs(Saved))
                SaveTo(Path);
        }

        string IUndoDraft.UndoName => AssetNames.DisplayName(Path);

        string? IUndoDraft.CaptureUndo() => Error is null ? UndoState.Write(Draft.ContentJSON(), Tags) : null;

        void IUndoDraft.RestoreUndo(string state)
        {
            JsonObject? meta = Draft.Meta;
            Draft = ControlProfileAsset.Parse(UndoState.Read(state, Tags).ToJsonString());
            Draft.Meta = meta;
            SyncWithEnum();
            Changed();
        }

        public void Revert()
        {
            Tags.Revert();
            Draft = Saved.Clone();
            SyncWithEnum();
            Changed();
        }

        public bool SaveAs(string path)
        {
            if (!SaveTo(path, true))
                return false;
            Path = path;
            Tags.Apply();
            return true;
        }

        public void Reload() => Load();

        public void Dispose() => AssetDrafts.Remove(this);

        private bool SaveTo(string path, bool copy = false)
        {
            if (ProjectService.Assets is not { } assets)
                return false;
            if (Error is not null)
            {
                Debug.LogError($"[Controls] {path} was not saved, because {Path} couldn't be read: {Error}");
                return false;
            }
            string full = assets.FullPath(path);
            ControlProfileAsset written = Draft.Clone();
            written.Meta = CurrentMeta(full) ?? written.Meta?.DeepClone().AsObject() ?? new JsonObject();
            if (copy || written.Meta["guid"] is null)
                written.Meta = new JsonObject { ["guid"] = AssetMeta.NewGuid(), ["tags"] = written.Meta["tags"]?.DeepClone() ?? new JsonArray() };
            try
            {
                written.Write(full);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Debug.LogError($"[Controls] Could not save {path}: {e.Message}");
                return false;
            }
            assets.RequestBuild(path);
            Draft.Meta = written.Meta.DeepClone().AsObject();
            Saved = Draft.Clone();
            Changed();
            Debug.Log($"[Controls] Saved {path}");
            AssetDrafts.Saved(path, this);
            return true;
        }

        private static JsonObject? CurrentMeta(string full)
        {
            if (!File.Exists(full))
                return null;
            try
            {
                return ControlProfileAsset.Read(full).Meta;
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidDataException)
            {
                return null;
            }
        }
    }
}
