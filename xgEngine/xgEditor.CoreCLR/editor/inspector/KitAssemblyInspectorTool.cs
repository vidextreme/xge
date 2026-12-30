// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Edits the selected .xgk (a kit assembly) with the same rows as the Kits panel's Assembly Settings. The draft lives
    // in a KitAssemblyDriver, so it survives selection changes that keep the file selected; Apply checks it against the kit's
    // other assemblies, writes the file and rebuilds the kit. The folder is read-only: a .xgk compiles the folder it's in.
    [InspectorTool("Kit Assembly", Icon = "Puzzle", Priority = 0, Tooltip = "Edits the selected kit assembly (.xgk)")]
    public sealed class KitAssemblyInspectorTool : IInspectorTool
    {
        private const float ActionRowHeight = 22.0f;
        private static string? _hook = Environment.GetEnvironmentVariable("XG_UI_TEST_KIT_ASSEMBLY_EDIT");

        public ToolUsability OnSelectItems(object[] selection) =>
            selection.LastOrDefault() is AssetRef asset && ProjectService.Current is not null
                && asset.Path.EndsWith(KitAssembly.Extension, StringComparison.OrdinalIgnoreCase)
                ? ToolUsability.Usable
                : ToolUsability.NotApplicable;

        public object? DriverKey(ToolSelection selection) => selection.ActiveObject as AssetRef?;

        public IToolDriver? CreateDriver(ToolSelection selection) =>
            selection.ActiveObject is AssetRef asset ? new KitAssemblyDriver(asset.Path, asset.FullPath) : null;

        public void OnInspectorGUI(InspectorToolContext context)
        {
            KitAssemblyDriver? driver = context.Driver as KitAssemblyDriver;
            using var area = Gui.ScrollArea("##xgk", default, ScrollAreaFlags.Padded);
            if (!area.IsOpen)
                return;
            Vector2 avail = Gui.AvailableSize;
            Gui.Draw.RectFilled(new Rect(new Vector2(-6.0f, -6.0f), new Vector2(avail.x + 6.0f, avail.y + 6.0f)), Style.Color(StyleColor.HeaderBg));
            using (Gui.Horizontal(6.0f))
            {
                Color32 tint = driver?.Editor.Value.IsEditor == true ? KitGui.EditorColor : KitGui.RuntimeColor;
                using (var icon = Gui.Canvas("##icon", new Vector2(18.0f, 18.0f)))
                    icon.Draw.Icon(Icon.Puzzle, new Vector2(9.0f, 9.0f), 18.0f, tint);
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label(driver is not null ? Path.GetFileName(driver.Path) : "Kit Assembly");
                Gui.FlexibleSpace();
                context.DrawLock();
            }
            if (driver is null || driver.Error is string error)
            {
                Gui.Space(4.0f);
                Gui.Label(driver?.Error ?? "This file can't be read.");
                return;
            }
            string details = driver.Kit is Kit kit ? $"{kit.Name}  ·  {kit.TypeLabel} kit  ·  builds {driver.Editor.Value.Name}.dll" : $"{driver.Path}  ·  not in a kit";
            using (var meta = Gui.Canvas("##details", new Vector2(MathF.Max(Gui.AvailableSize.x, 1.0f), MathF.Ceiling(Gui.MeasureText("Ag").y))))
                meta.Draw.Text(new Vector2(0.0f, 0.0f), Style.Color(StyleColor.TextDim), KitGui.Fit(details, meta.Bounds.Width));
            Gui.Tooltip(driver.FullPath);
            Gui.Space(4.0f);
            RunHook(driver);
            if (driver.ReadOnly)
                KitGui.Message("##xgk_readonly", "DLL kits are read-only", KitGui.WarnColor, Icon.Lock);
            using (Gui.Disabled(driver.ReadOnly))
                driver.Editor.OnGUI();
            if (driver.Problem is string problem)
                KitGui.Message("##xgk_problem", problem, KitGui.ErrorText, Icon.Error);
            if (driver.HasPendingChanges)
            {
                Gui.Space(6.0f);
                float width = MathF.Max(Gui.AvailableSize.x, 90.0f);
                float cell = width * 0.5f;
                using var canvas = Gui.Canvas("##xgk_actions", new Vector2(width, ActionRowHeight));
                bool revert = ToggleButton.Draw(canvas.Draw, "##revert", Rect.FromXYWH(1.0f, 0.0f, cell - 2.0f, ActionRowHeight), Icon.None, null, "Revert", null, null, false, true, ToggleDot.None).Clicked();
                bool apply = ToggleButton.Draw(canvas.Draw, "##apply", Rect.FromXYWH(cell + 1.0f, 0.0f, cell - 2.0f, ActionRowHeight), Icon.None, null, "Apply", null,
                    "Save the .xgk and rebuild the kit", true, true, ToggleDot.None).Clicked();
                if (revert)
                    driver.Revert();
                else if (apply)
                    driver.Apply();
            }
        }

        // XG_UI_TEST_KIT_ASSEMBLY_EDIT=version=<v>|description=<text>[:apply]: edits the shown .xgk once and logs the result.
        private static void RunHook(KitAssemblyDriver driver)
        {
            if (string.IsNullOrEmpty(_hook))
                return;
            string[] parts = _hook.Split(':');
            _hook = null;
            KitAssembly value = driver.Editor.Value.Clone();
            foreach (string part in parts)
            {
                if (part.StartsWith("version=", StringComparison.Ordinal))
                    value.Version = part["version=".Length..];
                else if (part.StartsWith("description=", StringComparison.Ordinal))
                    value.Description = part["description=".Length..];
            }
            value.IncludeFolder = driver.Editor.Value.IncludeFolder;
            driver.Editor.Load(value);
            Debug.Log($"[Kits] .xgk inspector edit: pending {driver.HasPendingChanges}");
            if (parts.Contains("apply"))
            {
                driver.Apply();
                Debug.Log($"[Kits] .xgk inspector apply: {driver.Problem ?? "saved"}");
            }
        }
    }

    // One .xgk being edited: the saved text, the editor holding the draft, and the kit it belongs to.
    public sealed class KitAssemblyDriver : IToolDriver, IUnsavedDraft
    {
        private string _saved = string.Empty;

        public KitAssemblyDriver(string path, string fullPath)
        {
            Path = path;
            FullPath = fullPath;
            Load();
            UnsavedChanges.Add(this);
        }

        public void Dispose() => UnsavedChanges.Remove(this);

        public string Path { get; }
        public string FullPath { get; }
        public Kit? Kit { get; private set; }
        internal KitAssemblyEditor Editor { get; } = new() { FolderEditable = false };
        public string? Error { get; private set; }
        // Why the last Apply was refused.
        public string? Problem { get; private set; }
        public bool ReadOnly => Kit?.IsDll ?? false;

        public bool HasPendingChanges => Error is null && KitJSON.Serialize(Editor.Value) != _saved;

        public void Apply()
        {
            Problem = null;
            if (!HasPendingChanges || ReadOnly)
                return;
            KitAssembly draft = Editor.Value;
            if (Kit is Kit kit)
            {
                List<KitAssembly> all = kit.Assemblies.Select(a => string.Equals(a.File, FullPath, StringComparison.OrdinalIgnoreCase) ? draft : a.Assembly).ToList();
                if (KitRules.ValidateAssemblies(all).FirstOrDefault() is string error)
                {
                    Problem = error;
                    return;
                }
            }
            if (!draft.Write(FullPath))
            {
                Problem = $"Can't write {System.IO.Path.GetFileName(FullPath)}";
                return;
            }
            _saved = KitJSON.Serialize(draft);
            Debug.Log($"[Kits] Saved {Path}");
            if (Kit is not null)
                KitService.Reload(true);
        }

        string IUndoDraft.UndoName => AssetNames.DisplayName(Path);

        string? IUndoDraft.CaptureUndo() => Error is null && !ReadOnly ? KitJSON.Serialize(Editor.Value) : null;

        void IUndoDraft.RestoreUndo(string state)
        {
            if (KitJSON.Deserialize<KitAssembly>(state) is not { } assembly)
                return;
            assembly.IncludeFolder = Editor.Value.IncludeFolder;
            Editor.Load(assembly);
            Problem = null;
        }

        public void Revert()
        {
            Problem = null;
            Load();
        }

        private void Load()
        {
            Kit = KitService.KitOf(Path);
            try
            {
                KitAssembly assembly = KitAssembly.Read(FullPath);
                KitAssemblyInfo? info = Kit?.Assemblies.FirstOrDefault(a => string.Equals(a.File, FullPath, StringComparison.OrdinalIgnoreCase));
                assembly.IncludeFolder = info?.Assembly.IncludeFolder ?? string.Empty;
                _saved = KitJSON.Serialize(assembly);
                Editor.Root = Kit?.RootFull;
                Editor.Load(assembly);
                Editor.KitAssemblies = () => KitService.Kits.Where(k => !k.User).SelectMany(k => k.Assemblies)
                    .Where(a => !a.Native && !string.Equals(a.File, FullPath, StringComparison.OrdinalIgnoreCase)).Select(a => a.Assembly.Name);
                Editor.IsEditorAssembly = name => KitService.Kits.SelectMany(k => k.Assemblies)
                    .Any(a => a.Assembly.IsEditor && string.Equals(a.Assembly.Name, name, StringComparison.OrdinalIgnoreCase));
                Error = null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                Error = $"Can't read {System.IO.Path.GetFileName(FullPath)}: {e.Message}";
            }
        }
    }
}
