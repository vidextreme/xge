// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.ui;

namespace xgEditor.CoreCLR
{
    // A draft the running UI shows before it is saved.
    internal interface IUIDraft
    {
        void Push(bool again);
    }

    // What the UI Document and UI Theme drivers share: a JSON file with an embedded meta, its draft, tags, saving, and
    // handing the draft to every place that shows it. Call Changed after every edit.
    public abstract class UIAssetDriver<T> : IAssetDriver, IUIDraft where T : class
    {
        private string _saved = string.Empty;
        private string _content = string.Empty;
        private int _contentVersion = -1;
        private string _pushedGuid = string.Empty;
        private string _pushed = string.Empty;

        protected UIAssetDriver(string path)
        {
            Path = path;
            Tags = new TagDraft(() => Path);
            Data = Empty();
            Load();
            AssetDrafts.Add(this);
        }

        public string Path { get; private set; }
        public string? Error { get; private set; }
        public T Data { get; private set; }
        public TagDraft Tags { get; }
        // Goes up with every change of the draft.
        public int Version { get; private set; }

        public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
        public string Guid => ProjectService.Assets?.GuidOf(Path) ?? MetaOf(Data)?["guid"]?.GetValue<string>() ?? string.Empty;
        public bool HasPendingChanges => Error is null && (Content != _saved || Tags.IsDirty);

        protected abstract string Label { get; }
        protected abstract T Empty();
        protected abstract T Parse(string text);
        protected abstract JsonObject Write(T data, bool withMeta);
        protected abstract JsonObject? MetaOf(T data);
        protected abstract void SetMeta(T data, JsonObject? meta);
        public abstract List<UIIssue> Issues();

        // The draft without its meta.
        public string Content
        {
            get
            {
                if (_contentVersion != Version)
                {
                    _content = Write(Data, false).ToJsonString();
                    _contentVersion = Version;
                }
                return _content;
            }
        }

        // Undo or redo, Revert or a reload replaced Data.
        public event Action? Restored;

        public void Changed() => Version++;

        public void Load()
        {
            Error = null;
            Version++;
            if (ProjectService.Assets is not { } assets)
            {
                Error = "No project is open.";
                return;
            }
            try
            {
                Data = Parse(File.ReadAllText(assets.FullPath(Path)));
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
            {
                Error = $"This {Label} can't be read: {e.Message}";
                Data = Empty();
            }
            _saved = Content;
            Restored?.Invoke();
        }

        public void Reload() => Load();

        // Replaces the draft, keeping the file's meta.
        public void Restore(string content)
        {
            JsonObject? meta = MetaOf(Data);
            T data = Parse(content);
            SetMeta(data, meta?.DeepClone().AsObject());
            Data = data;
            Version++;
            Restored?.Invoke();
        }

        // The draft of a file that isn't there yet.
        public void Fill(T data)
        {
            Data = data;
            Error = null;
            Version++;
        }

        public string State() => new JsonObject { ["content"] = Content, ["tags"] = new JsonArray(Tags.Get().Order(StringComparer.OrdinalIgnoreCase).Select(t => (JsonNode?)t).ToArray()) }.ToJsonString();

        string IUndoDraft.UndoName => Name;

        string? IUndoDraft.CaptureUndo() => Error is null ? State() : null;

        void IUndoDraft.RestoreUndo(string state) => RestoreState(state);

        string? IUndoDraft.DescribeUndo(string before, string after) => UIUndo.Describe(this, Name, before, after);

        public void RestoreState(string state)
        {
            JsonObject json = JsonNode.Parse(state)!.AsObject();
            string content = json["content"]!.GetValue<string>();
            string[] tags = json["tags"]!.AsArray().Select(t => t!.GetValue<string>()).ToArray();
            foreach (string tag in Tags.Get().Except(tags, StringComparer.OrdinalIgnoreCase).ToArray())
                Tags.Remove(tag);
            foreach (string tag in tags)
                Tags.Add(tag);
            if (content != Content)
                Restore(content);
        }

        public void Apply()
        {
            Tags.Apply();
            if (Content != _saved)
                SaveTo(Path, false);
        }

        public void Revert()
        {
            Tags.Revert();
            Restore(_saved);
        }

        public bool SaveAs(string path)
        {
            string[] tags = Tags.Get().ToArray();
            if (!SaveTo(path, true))
                return false;
            Tags.Revert();
            Path = path;
            foreach (string tag in tags)
                Tags.Add(tag);
            Tags.Apply();
            return true;
        }

        private bool SaveTo(string path, bool copy)
        {
            if (ProjectService.Assets is not { } assets)
                return false;
            if (Error is not null)
            {
                Debug.LogError($"[UI] {path} was not saved, because {Path} couldn't be read: {Error}");
                return false;
            }
            string full = assets.FullPath(path);
            JsonObject? meta = null;
            if (!copy && File.Exists(full))
            {
                try
                {
                    meta = MetaOf(Parse(File.ReadAllText(full)));
                }
                catch (Exception e) when (e is IOException or JsonException or InvalidDataException or InvalidOperationException)
                {
                }
            }
            meta ??= copy ? null : MetaOf(Data);
            if (meta?["guid"] is null)
                meta = new JsonObject { ["guid"] = AssetMeta.NewGuid(), ["tags"] = new JsonArray() };
            SetMeta(Data, meta.DeepClone().AsObject());
            try
            {
                JSONFile.WriteText(full, UIAssetFiles.ToText(Write(Data, true)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Debug.LogError($"[UI] Could not save {path}: {e.Message}");
                return false;
            }
            assets.RequestBuild(path);
            _saved = Content;
            Debug.Log($"[UI] Saved {path}");
            AssetDrafts.Saved(path, this);
            return true;
        }

        void IUIDraft.Push(bool again)
        {
            string guid = Error is null ? Guid : string.Empty;
            string content = guid.Length > 0 && Content != _saved ? Content : string.Empty;
            if (!again && guid == _pushedGuid && content == _pushed)
                return;
            if (_pushedGuid.Length > 0 && _pushedGuid != guid)
                Send(_pushedGuid, null);
            if (guid.Length > 0 && (content.Length > 0 || _pushed.Length > 0))
                Send(guid, content.Length > 0 ? content : null);
            (_pushedGuid, _pushed) = (guid, content);
        }

        private static void Send(string guid, string? json)
        {
            UIScripts.SetEdited(guid, json);
            if (ProjectService.HasScripts)
                UIBridge.SetEdited(guid, json);
        }

        public virtual void Dispose()
        {
            AssetDrafts.Remove(this);
            if (_pushed.Length > 0)
                Send(_pushedGuid, null);
        }
    }

    // The theme a document is shown with, kept up to date with the themes being edited.
    internal sealed class UIDocumentTheme
    {
        private static readonly UIThemeData _standard = UIThemeData.CreateDefault();
        private UITheme? _theme;
        private int _version;

        public UITheme Of(UIDocumentData document)
        {
            UIThemeData data = UIAssetReader.Theme(UIAssetReader.ThemeGuid(document)) ?? _standard;
            int version = AssetDrafts.All.OfType<UIThemeDriver>().Sum(d => d.Version);
            if (_theme is null)
                _theme = UITheme.Create(data, UIAssetReader.Theme);
            else if (!ReferenceEquals(_theme.Data, data) || _version != version)
                _theme.Set(data);
            _version = version;
            return _theme;
        }

        public void Release()
        {
            _theme?.Release();
            _theme = null;
        }
    }

    // One .xui being edited. No UI.
    public sealed class UIDocumentDriver : UIAssetDriver<UIDocumentData>
    {
        private readonly UIDocumentTheme _theme = new();

        public UIDocumentDriver(string path) : base(path)
        {
        }

        protected override string Label => "UI Document";
        protected override UIDocumentData Empty() => new();
        protected override UIDocumentData Parse(string text) => UIDocumentData.Parse(text);
        protected override JsonObject Write(UIDocumentData data, bool withMeta) => data.Write(withMeta);
        protected override JsonObject? MetaOf(UIDocumentData data) => data.Meta;
        protected override void SetMeta(UIDocumentData data, JsonObject? meta) => data.Meta = meta;

        // The theme it is shown with: its own, else the project's, as they are being edited.
        public UITheme Theme => _theme.Of(Data);

        public override void Dispose()
        {
            _theme.Release();
            base.Dispose();
        }

        public override List<UIIssue> Issues() => Error is null ? UICheck.Issues(Data, Context(Theme)) : new List<UIIssue> { new(string.Empty, Error, true) };

        public static UICheckContext Context(UITheme theme) => new()
        {
            Theme = theme,
            Document = guid => ResourceID.TryParse(guid, out ResourceID id) && Exists(guid) ? UIAssetReader.Document(guid) ?? UIFiles.LoadDocument(id.File) : null,
            Path = UIScripts.CheckPath,
            Type = UIScripts.HasType,
            Asset = Exists,
            Signals = UIGraphs.SignalsOf,
        };

        public static bool Exists(string guid) => ProjectService.Assets?.PathOf(guid) is not null || guid.StartsWith("e0f0", StringComparison.Ordinal);
    }

    // One .xuw being edited. No UI.
    public sealed class UIThemeDriver : UIAssetDriver<UIThemeData>
    {
        private UITheme? _resolved;
        private int _resolvedVersion = -1;

        public UIThemeDriver(string path) : base(path)
        {
        }

        protected override string Label => "UI Theme";
        protected override UIThemeData Empty() => new();
        protected override UIThemeData Parse(string text) => UIThemeData.Parse(text);
        protected override JsonObject Write(UIThemeData data, bool withMeta) => data.Write(withMeta);
        protected override JsonObject? MetaOf(UIThemeData data) => data.Meta;
        protected override void SetMeta(UIThemeData data, JsonObject? meta) => data.Meta = meta;

        // The draft with the themes it is based on.
        public UITheme Resolved
        {
            get
            {
                if (_resolved is null || _resolvedVersion != Version)
                {
                    _resolvedVersion = Version;
                    if (_resolved is not null && ReferenceEquals(_resolved.Data, Data))
                        _resolved.Set(Data);
                    else
                    {
                        _resolved?.Release();
                        _resolved = UITheme.Create(Data, UIAssetReader.Theme);
                    }
                }
                return _resolved;
            }
        }

        public override List<UIIssue> Issues() => Error is null ? UICheck.Issues(Data, Resolved, UIDocumentDriver.Exists) : new List<UIIssue> { new(string.Empty, Error, true) };

        // The documents of the project that use a style of this theme or one of its tokens directly.
        public static List<(string Path, string Element)> UsedBy(string themeGuid, Func<UIElementData, bool> uses)
        {
            List<(string, string)> found = new();
            if (ProjectService.Assets is not { } assets)
                return found;
            string standard = UISettingsPage.Load(assets.ProjectRoot).Theme;
            foreach (AssetEntry entry in assets.Index.Entries)
                if (entry.Kind == AssetKind.UIDocument && assets.GuidOf(entry.RelPath) is { } guid && UIAssetReader.Document(guid) is { } document
                    && (document.Theme.Length > 0 ? document.Theme : standard) == themeGuid)
                    foreach (UIElementData element in document.Elements.Where(uses))
                        found.Add((entry.RelPath, element.Title));
            return found;
        }
    }

    // UI files as they are being edited, else as saved.
    public static class UIAssetReader
    {
        private static readonly Dictionary<string, (long Stamp, object? Data)> _read = new(StringComparer.OrdinalIgnoreCase);

        public static UIDocumentData? Document(string guid) =>
            AssetDrafts.All.OfType<UIDocumentDriver>().FirstOrDefault(d => d.Error is null && d.Guid == guid)?.Data ?? Read(guid, UIDocumentData.Parse);

        // The driver that edits this data; null when it is the saved file.
        internal static UIDocumentDriver? Draft(UIDocumentData data) => AssetDrafts.All.OfType<UIDocumentDriver>().FirstOrDefault(d => ReferenceEquals(d.Data, data));

        // The theme a document is shown with: its own, else the project's. Empty: the engine's.
        public static string ThemeGuid(UIDocumentData data) => data.Theme.Length > 0 || ProjectService.Assets is not { } assets ? data.Theme : UISettingsPage.Load(assets.ProjectRoot).Theme;

        // As it is being edited, else as saved. Release it when done.
        public static UITheme ThemeOf(UIDocumentData data) => UITheme.Create(Theme(ThemeGuid(data)) ?? UIThemeData.CreateDefault(), Theme);

        public static UIThemeData? Theme(string guid) => guid.Length == 0 ? null :
            AssetDrafts.All.OfType<UIThemeDriver>().FirstOrDefault(d => d.Error is null && d.Guid == guid)?.Data ?? Read(guid, UIThemeData.Parse);

        private static T? Read<T>(string guid, Func<string, T> parse) where T : class
        {
            if (ProjectService.Assets is not { } assets || assets.PathOf(guid) is not { } path)
                return null;
            string full = assets.FullPath(path);
            long stamp = File.Exists(full) ? File.GetLastWriteTimeUtc(full).Ticks : 0;
            if (_read.TryGetValue(guid, out (long Stamp, object? Data) known) && known.Stamp == stamp)
                return known.Data as T;
            T? data = null;
            try
            {
                data = parse(File.ReadAllText(full));
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
            {
            }
            _read[guid] = (stamp, data);
            return data;
        }
    }
}
