// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace xg.ui
{
    // The files of UI Documents and Themes: the editor files and the built ones (one item whose UIJS chunk holds the JSON).
    public static class UIFiles
    {
        public const string DocumentExtension = ".xui";
        public const string DocumentDataExtension = "xdi";
        public const string ThemeExtension = ".xuw";
        public const string ThemeDataExtension = "xdw";
        public const string JSONChunkName = "UIJS";

        public static uint JSONChunk => (uint)('U' | ('I' << 8) | ('J' << 16) | ('S' << 24));

        // Assets as they are edited, unsaved changes included, by GUID text. Only the editor fills this.
        internal static readonly Dictionary<string, string> Edited = new();

        private static readonly Dictionary<ResourceGUID, UIDocumentData?> _documents = new();

        internal static string? ReadJSON(ResourceGUID guid, string extension)
        {
            if (Edited.TryGetValue(guid.ToString(), out string? edited))
                return edited;
            byte[]? bytes = Resources.ReadFile(guid, extension);
            if (bytes is null || Resources.ValidateChunkFile(bytes) != ChunkFileStatus.Valid || !Prefab.TryFirstItem(bytes, out ResourceGUID item)
                || !Resources.FindChunk(bytes, item, JSONChunk, out ulong offset, out ulong size))
                return null;
            return Encoding.UTF8.GetString(bytes, (int)offset, (int)size);
        }

        // The built document, kept until it changes; null when it isn't built or can't be read (logged once). Don't change it.
        public static UIDocumentData? LoadDocument(ResourceGUID guid)
        {
            if (guid.IsZero)
                return null;
            if (_documents.TryGetValue(guid, out UIDocumentData? cached))
                return cached;
            UIDocumentData? data = null;
            try
            {
                if (ReadJSON(guid, DocumentDataExtension) is { } json)
                    data = UIDocumentData.Parse(json);
                else
                    Debug.LogError($"[UI] The UI Document {guid} isn't built ({guid}.{DocumentDataExtension} is in no data folder)");
            }
            catch (Exception e) when (e is JsonException or InvalidDataException or InvalidOperationException)
            {
                Debug.LogError($"[UI] The UI Document {guid} can't be read: {e.Message}");
            }
            return _documents[guid] = data;
        }

        internal static void Forget(ResourceGUID guid) => _documents.Remove(guid);
        internal static void Clear() => _documents.Clear();
    }

    // A UI Document asset field: the .xui's GUID (zero = none).
    [StructLayout(LayoutKind.Sequential)]
    public struct UIDocumentRef : IEquatable<UIDocumentRef>
    {
        public ResourceGUID Guid;

        public UIDocumentRef(ResourceGUID guid) => Guid = guid;
        public readonly bool IsNone => Guid.IsZero;
        public static UIDocumentRef FromText(string? text) => ResourceID.TryParse(text, out ResourceID id) ? new UIDocumentRef(id.File) : default;
        public readonly bool Equals(UIDocumentRef other) => Guid.Equals(other.Guid);
        public override readonly bool Equals(object? obj) => obj is UIDocumentRef other && Equals(other);
        public override readonly int GetHashCode() => Guid.GetHashCode();
        public override readonly string ToString() => IsNone ? string.Empty : Guid.ToString();
    }

    // A UI Theme asset field: the .xuw's GUID (zero = the document's, else the project's).
    [StructLayout(LayoutKind.Sequential)]
    public struct UIThemeRef : IEquatable<UIThemeRef>
    {
        public ResourceGUID Guid;

        public UIThemeRef(ResourceGUID guid) => Guid = guid;
        public readonly bool IsNone => Guid.IsZero;
        public static UIThemeRef FromText(string? text) => ResourceID.TryParse(text, out ResourceID id) ? new UIThemeRef(id.File) : default;
        public readonly bool Equals(UIThemeRef other) => Guid.Equals(other.Guid);
        public override readonly bool Equals(object? obj) => obj is UIThemeRef other && Equals(other);
        public override readonly int GetHashCode() => Guid.GetHashCode();
        public override readonly string ToString() => IsNone ? string.Empty : Guid.ToString();
    }

    // Where a value of a style comes from.
    public readonly record struct UIStyleSource(UIStyleData Style, string State, JsonNode Value);

    // A theme ready to use: its tokens and styles with those it is based on, and the engine's copy of each style.
    public sealed unsafe class UITheme
    {
        public const int MaximumStates = 8;

        private static readonly Dictionary<ResourceGUID, UITheme> _loaded = new();
        private static ResourceGUID _default;

        private readonly Func<string, UIThemeData?>? _find;
        private readonly Dictionary<string, uint> _handles = new();
        private readonly List<string> _states = new();
        private readonly List<UIThemeData> _chain = new();

        public ResourceGUID Guid { get; }
        public UIThemeData Data => _chain[0];
        // This theme first, then those it is based on.
        public IReadOnlyList<UIThemeData> Chain => _chain;
        // Goes up when it changed.
        public int Version { get; private set; }

        private UITheme(UIThemeData data, ResourceGUID guid, Func<string, UIThemeData?>? find)
        {
            Guid = guid;
            _find = find;
            Set(data);
        }

        // find reads the themes this one is based on, by GUID text; null for the built ones.
        public static UITheme Create(UIThemeData data, Func<string, UIThemeData?>? find = null) => new(data, default, find);

        // The theme the project uses where nothing else is picked (Project Settings > UI).
        public static ResourceGUID DefaultGuid
        {
            get => _default;
            set
            {
                if (_default.Equals(value))
                    return;
                _default = value;
                UIRuntime.ThemeChanged();
            }
        }

        private static ResourceGUID _engineDefault;

        // A player's theme arrives with its settings, after the game's modules have started.
        internal static unsafe void SyncDefault()
        {
            ResourceGUID theme;
            UINative.XG_UIGetDefaultTheme(UINative.Engine, UINative.Module, &theme);
            if (theme.Equals(_engineDefault))
                return;
            _engineDefault = theme;
            DefaultGuid = theme;
        }

        public static UITheme Default => Load(_default);

        // The built theme, or the engine's own when guid is zero or can't be read.
        public static UITheme Load(ResourceGUID guid)
        {
            if (_loaded.TryGetValue(guid, out UITheme? cached))
                return cached;
            UIThemeData? data = guid.IsZero ? null : ReadBuilt(guid);
            return _loaded[guid] = new UITheme(data ?? UIThemeData.CreateDefault(), guid, null);
        }

        private static UIThemeData? ReadBuilt(ResourceGUID guid)
        {
            try
            {
                if (UIFiles.ReadJSON(guid, UIFiles.ThemeDataExtension) is { } json)
                    return UIThemeData.Parse(json);
                Debug.LogError($"[UI] The UI Theme {guid} isn't built ({guid}.{UIFiles.ThemeDataExtension} is in no data folder)");
            }
            catch (Exception e) when (e is JsonException or InvalidDataException or InvalidOperationException)
            {
                Debug.LogError($"[UI] The UI Theme {guid} can't be read: {e.Message}");
            }
            return null;
        }

        // Reads the themes again that are or are based on guid. True when one was in use.
        internal static bool Reload(ResourceGUID guid)
        {
            bool any = false;
            foreach (UITheme theme in _loaded.Values)
                if (theme.Guid.Equals(guid) || theme._chain.Any(t => t.BasedOn == guid.ToString()))
                {
                    if ((theme.Guid.IsZero ? null : ReadBuilt(theme.Guid)) is { } data)
                        theme.Set(data);
                    any = true;
                }
            return any;
        }

        internal static void ClearAll()
        {
            foreach (UITheme theme in _loaded.Values)
                theme.Release();
            _loaded.Clear();
        }

        public void Set(UIThemeData data)
        {
            _chain.Clear();
            _chain.Add(data);
            HashSet<string> seen = new();
            for (UIThemeData at = data; at.BasedOn.Length > 0 && seen.Add(at.BasedOn);)
            {
                UIThemeData? next = _find is not null ? _find(at.BasedOn) : ResourceID.TryParse(at.BasedOn, out ResourceID id) ? ReadBuilt(id.File) : null;
                if (next is null)
                    break;
                _chain.Add(at = next);
            }
            Version++;
            foreach ((string name, uint handle) in _handles)
                Fill(handle, name);
        }

        public UITokenData? Token(string name)
        {
            foreach (UIThemeData theme in _chain)
                if (theme.Token(name) is { } token)
                    return token;
            return null;
        }

        public UIStyleData? Style(string name)
        {
            foreach (UIThemeData theme in _chain)
                if (theme.Style(name) is { } style)
                    return style;
            return null;
        }

        public IEnumerable<UITokenData> Tokens => _chain.SelectMany(t => t.Tokens).DistinctBy(t => t.Name);
        public IEnumerable<UIStyleData> Styles => _chain.SelectMany(t => t.Styles).DistinctBy(s => s.Name);

        // The style and what it is based on, itself first. A theme's style can be based on the one of the same name below it.
        public List<UIStyleData> StyleChain(string name)
        {
            List<UIStyleData> chain = new();
            for (UIStyleData? at = Style(name); at is not null && !chain.Contains(at);)
            {
                chain.Add(at);
                if (at.BasedOn.Length == 0)
                    break;
                UIStyleData? next = Style(at.BasedOn);
                if (ReferenceEquals(next, at))
                    next = _chain.Select(t => t.Style(at.BasedOn)).FirstOrDefault(s => s is not null && !chain.Contains(s));
                at = next;
            }
            return chain;
        }

        // The value the style gives a property in a state, or null when it sets none there.
        public UIStyleSource? SourceOf(string style, string state, string property)
        {
            foreach (UIStyleData at in StyleChain(style))
                if (at.FindValues(state)?[property] is { } value)
                    return new UIStyleSource(at, state, value);
            return null;
        }

        // Reads a saved value, through its token when it is one.
        public bool TryRead(UIPropertyDef property, JsonNode? node, out UIValue value, out string? error)
        {
            if (UICatalog.TokenOf(property, node) is not { } name)
                return UICatalog.TryRead(property, node, out value, out error);
            value = default;
            if (Token(name) is not { } token)
            {
                error = $"There is no token \"{name}\" in the theme";
                return false;
            }
            if (token.Kind != property.Kind)
            {
                error = $"{property.Name} can't be the token \"{name}\", a {token.Kind}";
                return false;
            }
            return UICatalog.TryRead(property, token.Value, out value, out error);
        }

        // The engine's state for a name; a name of a style's or document's own takes one of the custom ones.
        public bool TryState(string name, out UIState state)
        {
            if (UICatalog.TryState(name, out state))
                return true;
            int index = _states.IndexOf(name);
            if (index < 0)
            {
                if (_states.Count >= MaximumStates || name.Length == 0)
                    return false;
                index = _states.Count;
                _states.Add(name);
            }
            state = UIState.Custom0 + (uint)index;
            return true;
        }

        // The engine's copy of a style, 0 when there is none of that name.
        internal uint HandleOf(string name)
        {
            if (name.Length == 0)
                return 0;
            if (_handles.TryGetValue(name, out uint handle))
                return handle;
            if (Style(name) is null || UINative.Engine == 0)
                return 0;
            handle = UINative.XG_UICreateStyle(UINative.Engine, UINative.Module);
            if (handle != 0)
            {
                _handles[name] = handle;
                Fill(handle, name);
            }
            return handle;
        }

        public void Release()
        {
            foreach (uint handle in _handles.Values)
                UINative.XG_UIDestroyStyle(UINative.Engine, UINative.Module, handle);
            _handles.Clear();
        }

        private void Fill(uint handle, string name)
        {
            UINative.XG_UIClearStyle(UINative.Engine, UINative.Module, handle);
            List<UIStyleData> chain = StyleChain(name);
            for (int i = chain.Count - 1; i >= 0; i--)
            {
                UIStyleData style = chain[i];
                Fill(handle, UIState.Normal, style.Values);
                if (style.Transition is { } transition)
                    foreach (UIState state in Enum.GetValues<UIState>())
                        if (state != UIState.Count)
                            UINative.XG_UISetStyleTransition(UINative.Engine, UINative.Module, handle, state, transition.Seconds, transition.Delay, (int)transition.Ease);
                foreach ((string key, JsonObject values) in style.States)
                    if (TryState(key, out UIState state))
                        Fill(handle, state, values);
                foreach ((string key, UITransitionData own) in style.StateTransitions)
                    if (TryState(key, out UIState state))
                        UINative.XG_UISetStyleTransition(UINative.Engine, UINative.Module, handle, state, own.Seconds, own.Delay, (int)own.Ease);
            }
        }

        private void Fill(uint handle, UIState state, JsonObject values)
        {
            foreach ((string name, JsonNode? node) in values)
                if (UICatalog.Find(name) is { } property && property.Has(UIPropertyFlags.Styled) && TryRead(property, node, out UIValue value, out _))
                {
                    if (property.IsText)
                        UINative.XG_UISetStyleText(UINative.Engine, UINative.Module, handle, state, property.Id, value.Text ?? string.Empty);
                    else
                        UINative.XG_UISetStyleValue(UINative.Engine, UINative.Module, handle, state, property.Id, &value.X);
                }
        }
    }
}
