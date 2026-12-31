// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Interface: how the editor looks, in every project and without one (~/ExtremeFocusGames/XGE/UserSettings/Editor.json).
    [ProjectSettingsPage("Interface", Group = "Editor", Icon = "Settings", Priority = 100, Id = "Editor", Tooltip = "How the editor looks, in every project")]
    internal sealed class InterfaceSettingsPage : ISettingsPage
    {
        internal const string HideLonePanelTabsKey = "hideLonePanelTabs";
        internal const string ShowShortcutHintsKey = "showShortcutHints";
        internal const string TintIconsKey = "tintIcons";
        internal const string AnimationsKey = "editorAnimations";
        // The key of the setting while it was only for Auto Hide.
        private const string OldAnimationsKey = "animatePanels";

        private sealed class Driver : SettingsFileDriver
        {
            public Driver(string path, string label) : base(path) => Label = label;

            public string Label { get; }

            public override void Apply()
            {
                base.Apply();
                ApplyToEditor(File);
            }
        }

        // Reads the global Editor.json and applies it; ScriptEntry.Init calls it before the first frame.
        internal static void Load() => ApplyToEditor(new SettingsFile(Path.Combine(SettingsPageContext.GlobalFolder, "Editor.json")));

        private static void ApplyToEditor(SettingsFile file)
        {
            ImUI.SetLonePanelGrip(file.GetBool(HideLonePanelTabsKey, true));
            ImUI.SetAnimations(Animations(file));
            Ribbon.ShowShortcutHints = file.GetBool(ShowShortcutHintsKey, true);
            ImUI.SetIconTints(file.GetBool(TintIconsKey, true));
            ScriptEditor.Kind = ScriptEditor.Parse(file.GetString(ScriptEditor.SettingKey, "auto"));
        }

        private static bool Animations(SettingsFile file) => file.GetBool(AnimationsKey, file.GetBool(OldAnimationsKey, true));

        public ISettingsDriver CreateDriver(SettingsPageContext context)
        {
            string path = context.DefaultPath(SettingsScope.Global);
            return new Driver(path, context.Relative(path));
        }

        public IReadOnlyList<SettingsCard> Describe(ISettingsDriver data)
        {
            Driver driver = (Driver)data;
            SettingsFile file = driver.File;
            SettingsCard icons = new SettingsCard("Icons", SettingsScope.Global, driver.Label) { Icon = Icon.Image }
                .Add(Setting.Toggle(TintIconsKey, "Tint Icons", () => file.GetBool(TintIconsKey, true),
                    on => file.Set(TintIconsKey, on),
                    "Assets, actors, components and states have their own icon color; off draws them grey. Icons with a color of their own, like files in the Navigator, keep it",
                    "icon color colour tint grey gray"));
            SettingsCard panels = new SettingsCard("Panels", SettingsScope.Global, driver.Label) { Icon = Icon.Cards }
                .Add(Setting.Toggle(HideLonePanelTabsKey, "Hide Lone Panel Tabs", () => file.GetBool(HideLonePanelTabsKey, true),
                    on => file.Set(HideLonePanelTabsKey, on),
                    "A panel alone in its dock area hides its tab and shows a grip bar; hovering the grip shows the tab",
                    "tab grip dock panel lone single hide"))
                .Add(Setting.Toggle(ShowShortcutHintsKey, "Show Shortcut Hints", () => file.GetBool(ShowShortcutHintsKey, true),
                    on => file.Set(ShowShortcutHintsKey, on),
                    "Tool buttons and toggles show their keyboard shortcut in small text at the bottom-right; tooltips always name it",
                    "shortcut key keyboard hint hotkey ribbon button"));
            SettingsCard motion = new SettingsCard("Animation", SettingsScope.Global, driver.Label) { Icon = Icon.Play }
                .Add(Setting.Toggle(AnimationsKey, "Editor Animations", () => Animations(file),
                    on => file.Set(AnimationsKey, on),
                    "The editor's own UI moves: panels slide and grow, highlights blink and the Scene camera glides. Off shows the result at once. It doesn't change the game",
                    "animation animate motion reduce slide auto hide panel play fullscreen expand fade blink camera"));
            SettingsCard tools = new SettingsCard("External Tools", SettingsScope.Global, driver.Label) { Icon = Icon.Code }
                .Add(new Setting(ScriptEditor.SettingKey, "External Script Editor", () =>
                {
                    int index = (int)ScriptEditor.Parse(file.GetString(ScriptEditor.SettingKey, "auto"));
                    string[] items = ScriptEditor.ChoiceLabels();
                    if (Gui.Combo("External Script Editor", ref index, items))
                        file.Set(ScriptEditor.SettingKey, ScriptEditor.KeyOf((ScriptEditorKind)index));
                    Gui.Tooltip("Opens scripts and shaders (double-click, Open Script) in this editor with the project's solution");
                })
                {
                    Tooltip = "Opens scripts and shaders (double-click, Open Script) in this editor with the project's solution",
                    Keywords = "ide visual studio code rider script editor external open solution",
                });
            return [icons, panels, motion, tools];
        }
    }

    // General: the manifest (read-only: renaming a project also renames its generated files) and the preview image the
    // Project Hub shows (ProjectSettings/project-thumb.png).
    [ProjectSettingsPage("General", Icon = "Settings", Priority = 0, Tooltip = "The project and its preview image")]
    internal sealed class GeneralSettingsPage : ISettingsPage
    {
        private const float PreviewSize = 96.0f;

        private sealed class Driver : ISettingsDriver
        {
            public required string Root;
            public required string Manifest;
            public string Name = string.Empty;
            public string EngineVersion = string.Empty;
            public string Namespace = string.Empty;
            public string? ManifestError;
            // null = unchanged, "" = remove the image, otherwise the file to copy in.
            public string? PendingImage;
            public volatile string? Chosen;
            public Texture? Preview;
            public string? PreviewPath;
            public DateTime PreviewTime;

            public string ThumbnailPath => Path.Combine(Root, "ProjectSettings", "project-thumb.png");
            public bool HasPendingChanges => PendingImage is not null;
            public string? LoadError => ManifestError;

            // The images undo goes back to: the saved one when the page opened, "" for none, else the file chosen. Apply
            // keeps a copy of the image it replaces.
            private const string First = "saved";
            private readonly Dictionary<string, string> _kept = new(StringComparer.Ordinal);
            private string _savedImage = First;

            string IUndoDraft.UndoName => "Project Preview Image";
            string IUndoDraft.UndoKind => "Settings";
            string? IUndoDraft.CaptureUndo() => PendingImage ?? _savedImage;
            string? IUndoDraft.DescribeUndo(string before, string after) => after.Length == 0 ? "Remove Project Preview Image" : "Set Project Preview Image";

            void IUndoDraft.RestoreUndo(string state) => PendingImage = state == _savedImage ? null : _kept.GetValueOrDefault(state, state);

            private void Keep(string image)
            {
                string folder = Path.Combine(Root, "Library", "Undo");
                Directory.CreateDirectory(folder);
                string copy = Path.Combine(folder, $"project-thumb-{Guid.NewGuid():N}.png");
                if (File.Exists(ThumbnailPath))
                    File.Copy(ThumbnailPath, copy, true);
                _kept[_savedImage] = File.Exists(ThumbnailPath) ? copy : string.Empty;
                _savedImage = image;
            }

            public void Apply()
            {
                if (PendingImage is null)
                    return;
                if (PendingImage.Length > 0 && string.Equals(Path.GetFullPath(PendingImage), Path.GetFullPath(ThumbnailPath), StringComparison.OrdinalIgnoreCase))
                {
                    PendingImage = null;
                    return;
                }
                Keep(PendingImage);
                if (PendingImage.Length == 0)
                {
                    if (File.Exists(ThumbnailPath))
                        File.Delete(ThumbnailPath);
                    Debug.Log("[Settings] Removed the project preview image");
                }
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(ThumbnailPath)!);
                    File.Copy(PendingImage, ThumbnailPath, true);
                    Debug.Log($"[Settings] Project preview image set from {PendingImage}");
                }
                PendingImage = null;
            }

            public void Revert() => PendingImage = null;

            public void Dispose()
            {
                Preview?.Dispose();
                Preview = null;
            }

            // The image to show: the pending one, else the saved one.
            public Texture? Image()
            {
                if (Chosen is string chosen)
                {
                    Chosen = null;
                    PendingImage = chosen;
                }
                string? path = PendingImage is null ? (File.Exists(ThumbnailPath) ? ThumbnailPath : null) : PendingImage.Length > 0 ? PendingImage : null;
                DateTime time = path is null ? default : File.GetLastWriteTimeUtc(path);
                if (path == PreviewPath && time == PreviewTime)
                    return Preview;
                Preview?.Dispose();
                Preview = null;
                PreviewPath = path;
                PreviewTime = time;
                if (path is not null && ImageFile.LoadRGBA(path, out int width, out int height) is byte[] pixels)
                {
                    Texture texture = new(pixels, width, height);
                    if (texture.IsValid)
                        Preview = texture;
                    else
                        texture.Dispose();
                }
                return Preview;
            }
        }

        public ISettingsDriver CreateDriver(SettingsPageContext context)
        {
            ProjectInfo? project = ProjectService.Current;
            Driver driver = new() { Root = context.ProjectRoot, Manifest = project?.ManifestPath ?? string.Empty };
            try
            {
                if (JsonNode.Parse(JSONFile.ReadShared(driver.Manifest)) is JsonObject root)
                {
                    driver.Name = Text(root, "Name");
                    driver.EngineVersion = Text(root, "EngineVersion");
                    driver.Namespace = Text(root, "ScriptsNamespace");
                }
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or ArgumentException)
            {
                driver.ManifestError = $"{Path.GetFileName(driver.Manifest)} can't be read: {e.Message}";
            }
            return driver;
        }

        public IReadOnlyList<SettingsCard> Describe(ISettingsDriver data)
        {
            Driver driver = (Driver)data;
            string manifest = Path.GetFileName(driver.Manifest);
            SettingsCard project = new SettingsCard("Project", SettingsScope.Shared, manifest) { Icon = Icon.Folder }
                .Add(Setting.ReadOnly("name", "Name", () => driver.Name, "Renaming a project also renames its generated files, so it isn't done here"))
                .Add(Setting.ReadOnly("engineVersion", "Engine Version", () => driver.EngineVersion))
                .Add(Setting.ReadOnly("namespace", "Scripts Namespace", () => driver.Namespace, "Set when the project was created; the build doesn't read it yet", "code"));
            SettingsCard preview = new SettingsCard("Preview Image", SettingsScope.Shared, "ProjectSettings/project-thumb.png")
            {
                Icon = Icon.Image,
                Description = "Shown next to the project in the Project Hub.",
            }.Add(new Setting("previewImage", "Preview Image", () => DrawPreview(driver)) { Keywords = "thumbnail picture hub icon" });
            return [project, preview];
        }

        private static void DrawPreview(Driver driver)
        {
            Texture? image = driver.Image();
            using (Gui.Horizontal(10.0f))
            {
                using (var canvas = Gui.Canvas("##preview", new Vector2(PreviewSize, PreviewSize)))
                {
                    Rect rect = Rect.FromXYWH(0.0f, 0.0f, PreviewSize, PreviewSize);
                    canvas.Draw.RectFilled(rect, Style.Color(StyleColor.SegmentBg), 4.0f);
                    if (image is not null)
                        canvas.Draw.Image(image, rect.Expanded(-4.0f));
                    else
                        canvas.Draw.Icon(Icon.Image, rect.Center, 28.0f, Style.Color(StyleColor.TextDim));
                    canvas.Draw.Rect(rect, Style.Color(StyleColor.Border), 4.0f);
                }
                using (Gui.Vertical())
                {
                    string state = driver.PendingImage is null ? image is null ? "No image" : "project-thumb.png"
                        : driver.PendingImage.Length == 0 ? "Removed (on Apply)" : Path.GetFileName(driver.PendingImage) + " (on Apply)";
                    Gui.Label(state);
                    if (Gui.Button("Choose Image..."))
                        FileDialog.OpenFile(path => driver.Chosen = path, "Images", "png");
                    Gui.Tooltip("A PNG file; it's copied into ProjectSettings/ on Apply");
                    using (Gui.Disabled(image is null))
                    {
                        if (Gui.Button("Remove Image"))
                            driver.PendingImage = string.Empty;
                    }
                }
            }
        }

        private static string Text(JsonObject root, string key) => root[key] switch
        {
            JsonValue value when value.TryGetValue(out string? text) => text,
            JsonValue value => value.ToJsonString(),
            _ => string.Empty,
        };
    }

    // Tags: the description and colour of each user tag (ProjectSettings/Tags.json). Renaming and deleting tags stay in
    // the Navigator, since they change assets.
    [ProjectSettingsPage("Tags", Icon = "Tag", Priority = 10, Tooltip = "Descriptions and colours of asset tags")]
    internal sealed class TagsSettingsPage : ISettingsPage
    {
        private sealed class TagDraft
        {
            public required string Tag;
            public int Count;
            public string Description = string.Empty;
            public string? Color;
            public string SavedDescription = string.Empty;
            public string? SavedColor;
            public readonly TextBuffer Buffer = new(512);
            public string Shown = "\u0001";
        }

        private sealed class Driver : ISettingsDriver
        {
            public required AssetTags? Tags;
            public readonly List<TagDraft> Drafts = new();

            string IUndoDraft.UndoName => "Tags";
            string IUndoDraft.UndoKind => "Settings";

            string? IUndoDraft.CaptureUndo() => new JsonObject(Drafts.Select(d => KeyValuePair.Create(d.Tag, (JsonNode?)new JsonObject { ["description"] = d.Description.Trim(), ["colour"] = d.Color }))).ToJsonString();

            void IUndoDraft.RestoreUndo(string state)
            {
                JsonObject root = JsonNode.Parse(state)!.AsObject();
                foreach (TagDraft draft in Drafts)
                    if (root[draft.Tag] is JsonObject saved)
                        (draft.Description, draft.Color) = (saved["description"]!.GetValue<string>(), saved["colour"]?.GetValue<string>());
            }

            public bool HasPendingChanges => Drafts.Any(d => d.Description.Trim() != d.SavedDescription || d.Color != d.SavedColor);
            public string? LoadError => Tags is null ? "The asset database isn't open." : Tags.SettingsReadable ? null
                : $"Tags.json can't be read, so it's left as it is. Fix or delete {Tags.SettingsPath}.";

            public void Load()
            {
                Drafts.Clear();
                if (Tags is null)
                    return;
                Dictionary<string, TagDraft> byTag = new(StringComparer.Ordinal);
                foreach (TagCount count in Tags.UserTags())
                    byTag[count.Tag] = new TagDraft { Tag = count.Tag, Count = count.Count };
                foreach ((string tag, string description, string? color) in Tags.TagSettings())
                {
                    if (!byTag.TryGetValue(tag, out TagDraft? draft))
                        byTag[tag] = draft = new TagDraft { Tag = tag };
                    draft.Description = draft.SavedDescription = description;
                    draft.Color = draft.SavedColor = color;
                }
                Drafts.AddRange(byTag.Values.OrderBy(d => d.Tag, StringComparer.OrdinalIgnoreCase));
            }

            public void Apply()
            {
                if (Tags is null || !Tags.SettingsReadable)
                    return;
                Tags.SetTagSettings(Drafts.Select(d => (d.Tag, d.Description, d.Color)));
                foreach (TagDraft draft in Drafts)
                {
                    draft.Description = draft.SavedDescription = draft.Description.Trim();
                    draft.SavedColor = draft.Color;
                }
            }

            public void Revert()
            {
                foreach (TagDraft draft in Drafts)
                {
                    draft.Description = draft.SavedDescription;
                    draft.Color = draft.SavedColor;
                }
            }
        }

        public ISettingsDriver CreateDriver(SettingsPageContext context)
        {
            Driver driver = new() { Tags = ProjectService.Assets?.Tags };
            driver.Load();
            return driver;
        }

        public IReadOnlyList<SettingsCard> Describe(ISettingsDriver data)
        {
            Driver driver = (Driver)data;
            SettingsCard card = new("Tags", SettingsScope.Shared, "ProjectSettings/Tags.json")
            {
                Icon = Icon.Tag,
                Description = driver.Drafts.Count == 0 ? "No asset has a tag yet. Add tags in the Navigator or the Inspector." : string.Empty,
            };
            foreach (TagDraft draft in driver.Drafts)
                card.Add(new Setting(draft.Tag, draft.Tag, () => DrawTag(draft))
                {
                    Keywords = draft.Description + " tag",
                    Validate = () => draft.Description.Length > 200 ? "Keep the description under 200 characters" : null,
                });
            return [card];
        }

        private static void DrawTag(TagDraft draft)
        {
            using (Gui.Font(FontStyle.Bold))
                Gui.Label(draft.Count > 0 ? $"{draft.Tag}  ({draft.Count} asset{(draft.Count == 1 ? string.Empty : "s")})" : $"{draft.Tag}  (unused)");
            if (draft.Description != draft.Shown)
            {
                draft.Buffer.Text = draft.Description;
                draft.Shown = draft.Description;
            }
            if (Gui.Field("Description", draft.Buffer))
                draft.Description = draft.Shown = draft.Buffer.Text;
            bool hasColor = draft.Color is not null;
            if (Gui.Checkbox("Colour", ref hasColor))
                draft.Color = hasColor ? "#5a8fd8" : null;
            if (draft.Color is string hex && Parse(hex) is Color32 color)
            {
                Span<float> rgb = [color.r / 255.0f, color.g / 255.0f, color.b / 255.0f];
                if (Gui.Field("Colour Value", rgb, new NumberFieldStyle { Flags = NumberFieldFlags.Color | NumberFieldFlags.Range, Min = 0.0f, Max = 1.0f, NotchTags = "r,g,b" }))
                    draft.Color = $"#{Byte(rgb[0]):x2}{Byte(rgb[1]):x2}{Byte(rgb[2]):x2}";
            }
            Gui.Space(4.0f);
        }

        private static byte Byte(float value) => (byte)Math.Clamp(MathF.Round(value * 255.0f), 0.0f, 255.0f);

        private static Color32? Parse(string hex) =>
            hex is { Length: 7 } && hex[0] == '#' && uint.TryParse(hex.AsSpan(1), System.Globalization.NumberStyles.HexNumber, null, out uint rgb)
                ? new Color32((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255) : null;
    }
}
