// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.ui;

namespace xgEditor.CoreCLR
{
    // The editor's door to the UI Documents of the game: the project's scripts have their own copy of the shared kit, reached
    // through that copy's xg.ui.UIBridge. Without scripts it is the editor's own copy.
    public static class UIScripts
    {
        private sealed class Door
        {
            public Action EditTick = null!;
            public Action<string, string?> SetEdited = null!;
            public Action<string> AssetChanged = null!;
            public Action<string> SetDefaultTheme = null!;
            public Func<string, bool, string, bool, string?> CheckPath = null!;
            public Func<string, bool> HasType = null!;
            public Func<string, bool, string> Members = null!;
            public Func<ulong, string, string?> Read = null!;
            public Func<string> Documents = null!;
            public Func<string> Status = null!;
            public Func<uint, string?> Elements = null!;
            public Func<uint, float, float, string> ElementAt = null!;
            public Func<uint, string, string, string, string> Send = null!;
            public Func<float[], float[], float, string?> Raycast = null!;
            public Func<uint, float, float, string> Click = null!;
        }

        private static Door? _door;

        // Changes when the scripts were loaded again.
        public static int Generation { get; private set; }

        public static void Drop()
        {
            _door = null;
            Generation++;
        }

        private static Door Open()
        {
            if (_door is not null)
                return _door;
            Assembly own = typeof(UIBridge).Assembly;
            Assembly kit = ProjectService.ScriptContext?.Assemblies.FirstOrDefault(a => a.GetName().Name == own.GetName().Name) ?? own;
            Type bridge = kit.GetType(typeof(UIBridge).FullName!, true)!;
            T Get<T>(string name) where T : Delegate => bridge.GetMethod(name, BindingFlags.Public | BindingFlags.Static)!.CreateDelegate<T>();
            return _door = new Door
            {
                EditTick = Get<Action>(nameof(UIBridge.EditTick)),
                SetEdited = Get<Action<string, string?>>(nameof(UIBridge.SetEdited)),
                AssetChanged = Get<Action<string>>(nameof(UIBridge.AssetChanged)),
                SetDefaultTheme = Get<Action<string>>(nameof(UIBridge.SetDefaultTheme)),
                CheckPath = Get<Func<string, bool, string, bool, string?>>(nameof(UIBridge.CheckPath)),
                HasType = Get<Func<string, bool>>(nameof(UIBridge.HasType)),
                Members = Get<Func<string, bool, string>>(nameof(UIBridge.Members)),
                Read = Get<Func<ulong, string, string?>>(nameof(UIBridge.Read)),
                Documents = Get<Func<string>>(nameof(UIBridge.Documents)),
                Status = Get<Func<string>>(nameof(UIBridge.Status)),
                Elements = Get<Func<uint, string?>>(nameof(UIBridge.Elements)),
                ElementAt = Get<Func<uint, float, float, string>>(nameof(UIBridge.ElementAt)),
                Send = Get<Func<uint, string, string, string, string>>(nameof(UIBridge.Send)),
                Raycast = Get<Func<float[], float[], float, string?>>(nameof(UIBridge.Raycast)),
                Click = Get<Func<uint, float, float, string>>(nameof(UIBridge.Click)),
            };
        }

        public static void EditTick() => Open().EditTick();
        public static void SetEdited(string guid, string? json) => Open().SetEdited(guid, json);
        public static void AssetChanged(string guid) => Open().AssetChanged(guid);
        public static void SetDefaultTheme(string guid) => Open().SetDefaultTheme(guid);
        public static string? CheckPath(UISlotData slot, UIPath path, bool method) => Open().CheckPath(slot.Type, slot.IsItem, path.ToString(), method);
        public static bool HasType(string key) => Open().HasType(key);
        // What a path reads from an actor of the scene now, or null.
        public static object? Read(ulong actor, UIPath path) => Open().Read(actor, path.ToString()) is not { } json ? null : JsonNode.Parse(json) is not JsonValue value ? null
            : value.TryGetValue(out bool on) ? on : value.TryGetValue(out double number) ? (float)number : value.GetValue<string>();
        public static string? Elements(uint document) => Open().Elements(document);
        public static string ElementAt(uint document, float x, float y) => Open().ElementAt(document, x, y);
        public static string Send(uint document, string action, string element, string text) => Open().Send(document, action, element, text);
        public static JsonObject? Raycast(float[] origin, float[] direction, float maxDistance) => Open().Raycast(origin, direction, maxDistance) is { } json ? JsonNode.Parse(json)!.AsObject() : null;
        public static string Click(uint document, float x, float y) => Open().Click(document, x, y);
        public static JsonArray Documents() => JsonNode.Parse(Open().Documents())!.AsArray();
        public static JsonObject Status() => JsonNode.Parse(Open().Status())!.AsObject();

        // [(path, type)]: the members or methods of a component or item type; type empty = the component types.
        public static List<(string Path, string Type)> Members(string type, bool methods) =>
            JsonNode.Parse(Open().Members(type, methods))!.AsArray().Select(m => (m!["path"]!.GetValue<string>(), m["type"]?.GetValue<string>() ?? string.Empty)).ToList();
    }

    // Once a frame: shows UI Documents in the Game view while the game isn't played, and gives the game's UI its input, the
    // project's default theme and every asset that was built again.
    public static class UILink
    {
        private static int _generation = -1;
        // The first build of a project is done, so every document can be read.
        private static bool _ready;
        private static string? _theme;
        private static UIProjectSettings? _settings;
        private static readonly HashSet<string> _changed = new();

        // The render view and place of the Game view, from the panel that drew it last.
        public static (ulong View, float X, float Y, float Width, float Height) GameView { get; set; }
        private static ulong _shownView;

        public static void AssetBuilt(string path, string guid)
        {
            if (UIAssetFiles.IsDocument(path) || UIAssetFiles.IsTheme(path) || FontAssets.IsFont(path) || AssetIndex.KindOf(Path.GetExtension(path).TrimStart('.')) == AssetKind.Image)
                _changed.Add(guid);
        }

        public static void Update()
        {
            if (ProjectService.Assets is not { } assets)
                return;
            if (_generation != UIScripts.Generation)
            {
                _generation = UIScripts.Generation;
                _theme = null;
                foreach (IAssetDriver driver in AssetDrafts.All)
                    (driver as IUIDraft)?.Push(true);
            }
            UIProjectSettings settings = UISettingsPage.Load(assets.ProjectRoot);
            string theme = settings.Theme;
            if (!ReferenceEquals(_settings, settings))
            {
                _settings = settings;
                UI.SetReferenceSize(settings.ReferenceWidth, settings.ReferenceHeight);
                UI.SetFallbackFonts(settings.FallbackFonts.Where(f => ResourceID.TryParse(f, out _)).Select(f => ResourceID.Parse(f).File).ToArray());
            }
            if (_theme != theme)
            {
                _theme = theme;
                UIScripts.SetDefaultTheme(theme);
                UIBridge.SetDefaultTheme(theme);
            }
            foreach (string guid in _changed)
            {
                string path = assets.PathOf(guid) ?? string.Empty;
                if (ResourceID.TryParse(guid, out ResourceID id))
                    UI.InvalidateAsset(id.File);
                if (!UIAssetFiles.IsDocument(path) && !UIAssetFiles.IsTheme(path))
                    continue;
                UIScripts.AssetChanged(guid);
                UIBridge.AssetChanged(guid);
            }
            _changed.Clear();
            foreach (IAssetDriver driver in AssetDrafts.All)
                (driver as IUIDraft)?.Push(false);
            if (_shownView != GameView.View)
                UI.SetGameViewRect(_shownView, 0.0f, 0.0f, 0.0f, 0.0f);
            _shownView = GameView.View;
            UI.SetGameViewRect(GameView.View, GameView.X, GameView.Y, GameView.Width, GameView.Height);
            UI.SetInputActive(PlayMode.State == PlayState.Playing);
            _ready |= assets.PendingBuilds == 0;
            if (_ready && PlayMode.State == PlayState.Edit)
                UIScripts.EditTick();
        }
    }
}
