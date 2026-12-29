// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.imui;
using xg.math;

namespace xg.editor
{
    // Marks an ISettingsPage for the Project Settings dialog. Found by the Tools assembly scan (project editor scripts
    // too), dropped with its assembly. Pages without a Group come first; groups are ordered by their lowest Priority.
    [AttributeUsage(AttributeTargets.Class, Inherited = false)]
    public sealed class ProjectSettingsPageAttribute : Attribute
    {
        public ProjectSettingsPageAttribute(string name) => Name = name;
        public string Name { get; }
        public string? Group { get; set; }
        // A built-in Icon name or an image path; IconColor "#RRGGBB".
        public string? Icon { get; set; }
        public string? IconColor { get; set; }
        public int Priority { get; set; }
        public string? Tooltip { get; set; }
        // The page's file name for SettingsPageContext.DefaultPath (default: the name without spaces).
        public string? Id { get; set; }
    }

    // A page of the Project Settings dialog. The page is presentation: CreateDriver loads the data for one opening of the
    // dialog (or for code that reads or changes settings without it), and Describe lists the cards and settings over that
    // data. Search reads the descriptions, so it finds settings on pages that were never drawn.
    public interface ISettingsPage
    {
        ISettingsDriver CreateDriver(SettingsPageContext context);

        // Called every frame while the dialog is open; build it from the driver's current data.
        IReadOnlyList<SettingsCard> Describe(ISettingsDriver driver);
    }

    // The data of a settings page. Apply runs only when every setting of every page validates. Its edits are undone through
    // IUndoDraft while the dialog is open: a driver with data of its own implements CaptureUndo and RestoreUndo (the
    // defaults record nothing); SettingsFileDriver does it for its file.
    public interface ISettingsDriver : IToolDriver, IUndoDraft
    {
        string IUndoDraft.UndoName => "Project Settings";
        string IUndoDraft.UndoKind => "Settings";
        string? IUndoDraft.CaptureUndo() => null;
        void IUndoDraft.RestoreUndo(string state) { }

        // Why the page's file can't be read (shown on the page; Apply must never overwrite it), or null.
        string? LoadError => null;
    }

    // What a page knows about where it runs. Confirm and PromptName go through the editor's dialogs when the Project
    // Settings dialog hosts the page; without it they do nothing.
    public sealed class SettingsPageContext
    {
        public required string ProjectRoot { get; init; }
        public required string PageId { get; init; }
        public Action<SettingsConfirm> Confirm { get; init; } = _ => { };
        public Action<SettingsNamePrompt> PromptName { get; init; } = _ => { };
        // Shows this page in the dialog (clears the search), e.g. from a search result.
        public Action Show { get; init; } = () => { };
        // While a card's DrawBody runs: the height its body may take to fill the dialog down to the footer (0 without
        // the dialog). Bodies with their own scroll areas use it to grow with the window.
        public float FillHeight { get; set; }

        public string SharedFolder => Path.Combine(ProjectRoot, "ProjectSettings");
        public string PersonalFolder => Path.Combine(ProjectRoot, "UserSettings");

        // %USERPROFILE%/ExtremeFocusGames/XGE/UserSettings: the user's settings for every project (and without one).
        public static string GlobalFolder { get; } =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "ExtremeFocusGames", "XGE", "UserSettings");

        public string Folder(SettingsScope scope) => scope switch
        {
            SettingsScope.Shared => SharedFolder,
            SettingsScope.Global => GlobalFolder,
            _ => PersonalFolder,
        };

        // <scope folder>/<page id>.json, for pages without a file of their own.
        public string DefaultPath(SettingsScope scope) => Path.Combine(Folder(scope), PageId + ".json");

        // A path relative to the project, with forward slashes, for a card's File line; under the user's profile it
        // starts with ~/ instead.
        public string Relative(string path)
        {
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (path.StartsWith(GlobalFolder, StringComparison.OrdinalIgnoreCase))
                return "~/" + System.IO.Path.GetRelativePath(profile, path).Replace('\\', '/');
            return System.IO.Path.GetRelativePath(ProjectRoot, path).Replace('\\', '/');
        }
    }

    public sealed class SettingsConfirm
    {
        public required string Title { get; init; }
        public required string Message { get; init; }
        public string Detail { get; init; } = string.Empty;
        public string YesLabel { get; init; } = "Yes";
        public string NoLabel { get; init; } = "No";
        public required Action Confirm { get; init; }
    }

    // Asks for a name (the editor's create flow): Validate returns an error or null; Commit returns an error or null.
    public sealed class SettingsNamePrompt
    {
        public required string Title { get; init; }
        public string Context { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public Func<string, string?>? Validate { get; init; }
        public required Func<string, string?> Commit { get; init; }
    }

    // A card of a page: a title, where it's stored (Scope and File, shown at the top of the card) and its settings.
    // DrawBody replaces the settings' rows for cards with their own layout; the settings still feed search.
    public sealed class SettingsCard
    {
        public SettingsCard(string title, SettingsScope scope, string? file = null)
        {
            Title = title;
            Scope = scope;
            File = file;
        }

        public string Title { get; }
        public SettingsScope Scope { get; }
        // Project-relative path of the file the card is stored in.
        public string? File { get; init; }
        public Icon Icon { get; init; } = Icon.Settings;
        public string Description { get; init; } = string.Empty;
        public List<Setting> Settings { get; } = new();
        public Action? DrawBody { get; init; }

        public SettingsCard Add(Setting setting)
        {
            Settings.Add(setting);
            return this;
        }
    }

    // One setting: Key (unique on its page), Label and Keywords for search, Draw (the row, label included), Validate
    // (an error or null). SearchOnly settings are listed in search results only (entries of a list the page draws itself).
    public sealed class Setting
    {
        public Setting(string key, string label, Action draw)
        {
            Key = key;
            Label = label;
            Draw = draw;
        }

        public string Key { get; }
        public string Label { get; }
        public Action Draw { get; }
        public string Keywords { get; init; } = string.Empty;
        public string Tooltip { get; init; } = string.Empty;
        public Func<string?>? Validate { get; init; }
        public bool SearchOnly { get; init; }

        public string? Error()
        {
            try
            {
                return Validate?.Invoke();
            }
            catch (Exception e)
            {
                return e.Message;
            }
        }

        // Standard rows over getters and setters.
        public static Setting Toggle(string key, string label, Func<bool> get, Action<bool> set, string tooltip = "", string keywords = "") => new(key, label, () =>
        {
            bool value = get();
            if (Gui.Checkbox(label, ref value))
                set(value);
            if (tooltip.Length > 0)
                Gui.Tooltip(tooltip);
        }) { Tooltip = tooltip, Keywords = keywords };

        // notchTags labels the field ("Hz", "steps"; see NumberFieldStyle).
        public static Setting Int(string key, string label, Func<int> get, Action<int> set, Func<int, string?>? validate = null, string tooltip = "", string keywords = "",
            string? notchTags = null) => new(key, label, () =>
        {
            int value = get();
            if (notchTags is null)
            {
                if (Gui.Field(label, ref value))
                    set(value);
            }
            else
            {
                Span<float> number = stackalloc float[1] { value };
                if (Gui.Field(label, number, new NumberFieldStyle { Flags = NumberFieldFlags.Integer, NotchTags = notchTags }))
                    set((int)MathF.Round(number[0]));
            }
            if (tooltip.Length > 0)
                Gui.Tooltip(tooltip);
        }) { Tooltip = tooltip, Keywords = keywords, Validate = validate is null ? null : () => validate(get()) };

        public static Setting Float(string key, string label, Func<float> get, Action<float> set, Func<float, string?>? validate = null, string tooltip = "", string keywords = "",
            string? notchTags = null) => new(key, label, () =>
        {
            float value = get();
            if (notchTags is null)
            {
                if (Gui.Field(label, ref value))
                    set(value);
            }
            else
            {
                Span<float> number = stackalloc float[1] { value };
                if (Gui.Field(label, number, NumberFieldStyle.Tagged(notchTags)))
                    set(number[0]);
            }
            if (tooltip.Length > 0)
                Gui.Tooltip(tooltip);
        }) { Tooltip = tooltip, Keywords = keywords, Validate = validate is null ? null : () => validate(get()) };

        // A text field; the buffer follows get() whenever it changes outside the field (Revert).
        public static Setting Text(string key, string label, Func<string> get, Action<string> set, Func<string, string?>? validate = null, string tooltip = "", string keywords = "")
        {
            TextBuffer buffer = new(1024);
            string shown = string.Empty;
            return new Setting(key, label, () =>
            {
                string value = get();
                if (value != shown)
                {
                    buffer.Text = value;
                    shown = value;
                }
                if (Gui.Field(label, buffer))
                {
                    shown = buffer.Text;
                    set(shown);
                }
                if (tooltip.Length > 0)
                    Gui.Tooltip(tooltip);
            }) { Tooltip = tooltip, Keywords = keywords, Validate = validate is null ? null : () => validate(get()) };
        }

        public static Setting ReadOnly(string key, string label, Func<string> get, string tooltip = "", string keywords = "") => new(key, label, () =>
        {
            Gui.PropertyLabel(label, get());
            if (tooltip.Length > 0)
                Gui.Tooltip(tooltip);
        }) { Tooltip = tooltip, Keywords = keywords };
    }

    // The driver of a page stored in one JSON file (SettingsFile): the usual base for simple pages.
    public class SettingsFileDriver : ISettingsDriver
    {
        public SettingsFileDriver(string path) => File = new SettingsFile(path);

        public SettingsFile File { get; }
        public virtual bool HasPendingChanges => File.HasChanges;
        public virtual string? LoadError => File.Error is null ? null : $"{System.IO.Path.GetFileName(File.Path)} can't be read, so it's left as it is: {File.Error}";

        public virtual void Apply() => File.Apply();

        public virtual void Revert() => File.Revert();

        public virtual string UndoName => UndoLabels.Title(System.IO.Path.GetFileNameWithoutExtension(File.Path));
        public string UndoKind => "Settings";

        public virtual string? CaptureUndo() => File.Error is null ? File.Draft.ToJsonString() : null;

        public virtual void RestoreUndo(string state) => File.Restore((System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(state)!);

        public virtual void Dispose() { }
    }

    // A page whose settings live in <scope folder>/<page id>.json.
    public abstract class SettingsFilePage : ISettingsPage
    {
        protected virtual SettingsScope Scope => SettingsScope.Shared;

        public ISettingsDriver CreateDriver(SettingsPageContext context)
        {
            SettingsFileDriver driver = new(context.DefaultPath(Scope));
            FileLabel = context.Relative(driver.File.Path);
            return driver;
        }

        public IReadOnlyList<SettingsCard> Describe(ISettingsDriver driver) => Describe(((SettingsFileDriver)driver).File);

        // The project-relative file, for the cards' File line.
        protected string FileLabel { get; private set; } = string.Empty;

        protected abstract IReadOnlyList<SettingsCard> Describe(SettingsFile file);
    }

    public static class SettingsPages
    {
        public static string IdOf(Type type, ProjectSettingsPageAttribute attribute)
        {
            if (!string.IsNullOrEmpty(attribute.Id))
                return attribute.Id;
            string id = new(attribute.Name.Where(char.IsLetterOrDigit).ToArray());
            return id.Length > 0 ? id : type.Name;
        }

        // Creates a page's driver without the dialog, for code that reads or changes settings. Dispose it when done.
        public static ISettingsDriver? CreateDriver<TPage>(string projectRoot) where TPage : ISettingsPage
        {
            Tools? tools = Subsystem.Get<Tools>();
            foreach (SettingsPageEntry entry in tools?.SettingsPages ?? Array.Empty<SettingsPageEntry>())
                if (entry.Page is TPage)
                    return entry.Page.CreateDriver(new SettingsPageContext { ProjectRoot = projectRoot, PageId = entry.Id });
            return null;
        }
    }

    // A registered page: one instance of each [ProjectSettingsPage] class.
    public sealed class SettingsPageEntry
    {
        internal SettingsPageEntry(ISettingsPage page, ProjectSettingsPageAttribute attribute, string id, int order)
        {
            Page = page;
            Attribute = attribute;
            Id = id;
            Order = order;
            Icon = ComponentIcons.Resolve(attribute.Icon, attribute.IconColor, imui.Icon.Settings);
        }

        public ISettingsPage Page { get; }
        public ProjectSettingsPageAttribute Attribute { get; }
        public string Id { get; }
        public string Name => Attribute.Name;
        public string? Group => Attribute.Group;
        internal int Order { get; }
        public ComponentIcon Icon { get; }
    }
}
