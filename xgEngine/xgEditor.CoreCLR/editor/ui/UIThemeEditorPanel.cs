// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;
using xg.ui;
using Row = xgEditor.CoreCLR.ChoreoRows.Row;

namespace xgEditor.CoreCLR
{
    // The UI Theme Editor (Center slot): one .xut at a time. Left its tokens and styles, in the middle the chosen style in
    // every state as the game draws it, right the values of the state that is picked.
    [PanelTool("UI Theme Editor", Icon = "UITheme", Unique = true, Priority = 9, Tooltip = "Edit .xut UI Themes")]
    public sealed unsafe partial class UIThemeEditorPanel : Panel, IPanelTool, IPersistentPanel
    {
        private const float RowHeight = 22.0f;
        private const float BarHeight = 28.0f;
        private const float SplitterWidth = 5.0f;
        private const float DefaultLeft = 380.0f;
        private const float DefaultRight = 370.0f;

        private readonly ContextMenuHost _menu = new("##ut_menu");
        private readonly UIFields _fields = new();
        private readonly TagField _tags = new("##ut_tags", TagFieldMode.Asset);
        private readonly ChoreoRows _styleRows = new("##ut_style_rows");
        private readonly ChoreoRows _usedRows = new("##ut_used_rows");
        private float _leftWidth = DefaultLeft;
        private float _rightWidth = DefaultRight;
        private int _leftTab;
        private int _rightTab;
        private string _style = string.Empty;
        private string _state = "Normal";
        private string? _pendingPath;

        private UIView? _ui;
        private ulong _view;
        private int _viewWidth;
        private int _viewHeight;
        private (int Version, string Style, int States) _shown = (-1, string.Empty, 0);
        private List<string> _shownStates = new();

        private List<(string Path, string Element)> _usedBy = new();
        private string _usedFor = string.Empty;
        private int _usedVersion = -1;

        public UIThemeEditorPanel() => UndoCommands.Override = ChoreoUndoSource.InPlay;

        public override string Title => "UI Theme Editor";
        public override string? MenuPath => "General/UI Theme Editor";
        public override DockSlot Slot => DockSlot.Center;
        public override Icon PanelIcon => Icon.UITheme;
        public override PanelFlags Flags => PanelFlags.NoPadding | PanelFlags.NoScrollbar;

        public int InstanceIndex { get; set; }
        public UIThemeDriver? Driver { get; private set; }
        private UIThemeData Data => Driver!.Data;
        private UITheme Resolved => Driver!.Resolved;
        private UIStyleData? Shown => Resolved.Style(_style);
        // Null while the shown style belongs to the theme this one is based on.
        private UIStyleData? Own => Data.Styles.Find(s => s.Name == _style);

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.Usable;

        // ------------------------------------------------------------
        // Opening
        // ------------------------------------------------------------

        public static UIThemeEditorPanel Open(string path, string style = "")
        {
            bool wasOpen = ImUI.RegisteredPanels.OfType<UIThemeEditorPanel>().Any(p => p.IsOpen);
            UIThemeEditorPanel panel = Open<UIThemeEditorPanel>();
            if (!wasOpen)
                panel.Dock();
            panel.Edit(path);
            if (style.Length > 0 && panel.Driver is { Error: null } && panel.Resolved.Style(style) is not null)
                panel._style = style;
            panel.Focus();
            return panel;
        }

        public JsonObject? SaveState()
        {
            JsonObject state = new() { ["leftWidth"] = _leftWidth, ["rightWidth"] = _rightWidth, ["leftTab"] = _leftTab, ["rightTab"] = _rightTab };
            if (Driver is { } driver)
                (state["asset"], state["style"]) = (driver.Path, _style);
            return state;
        }

        public void LoadState(JsonObject state)
        {
            _leftWidth = LayoutState.Number(state, "leftWidth", DefaultLeft);
            _rightWidth = LayoutState.Number(state, "rightWidth", DefaultRight);
            _leftTab = LayoutState.Integer(state, "leftTab", 0);
            _rightTab = LayoutState.Integer(state, "rightTab", 0);
            string asset = LayoutState.Text(state, "asset");
            if (asset.Length == 0 || ProjectService.Assets is not { } assets || !File.Exists(assets.FullPath(asset)))
                return;
            Edit(asset);
            _style = LayoutState.Text(state, "style");
        }

        public void Edit(string path)
        {
            if (Driver is { } current && string.Equals(current.Path, path, StringComparison.OrdinalIgnoreCase))
                return;
            if (Driver is not { HasPendingChanges: true } unsaved)
            {
                Switch(path);
                return;
            }
            _pendingPath = path;
            ConfirmDialog.Open(new ConfirmRequest
            {
                Title = "Unsaved UI Theme",
                Message = $"{unsaved.Name} has unsaved changes.",
                Detail = "Save them before opening the other theme?",
                YesLabel = "Save",
                AltLabel = "Discard",
                NoLabel = "Cancel",
                DrawPreview = (draw, rect) => draw.Icon(Icon.UITheme, rect.Center, 28.0f, AssetIndex.UIThemeColor),
                Confirm = () =>
                {
                    Driver?.Apply();
                    Switch(_pendingPath);
                },
                Alt = () => Switch(_pendingPath),
            });
        }

        private void Switch(string? path)
        {
            if (path is null)
                return;
            CloseTheme();
            Driver = new UIThemeDriver(path);
            _style = Resolved.Styles.FirstOrDefault()?.Name ?? string.Empty;
            _state = "Normal";
            Debug.Log($"[UI] Editing {path}");
        }

        private void CloseTheme()
        {
            DropView();
            Driver?.Dispose();
            Driver = null;
        }

        private void DropView()
        {
            _ui?.Dispose();
            _ui = null;
            if (_view != 0)
                SceneViews.Destroy(_view);
            _view = 0;
            _shown = (-1, string.Empty, 0);
        }

        protected override void OnDestroy() => CloseTheme();
        protected override void OnDisable() => DropView();

        // Every edit goes through here. It returns why it was refused, or null.
        private string? Do(string label, Func<string?> change)
        {
            if (Driver is not { Error: null } driver)
                return null;
            string? refused;
            using (ChoreoUndoSource.Current?.Group(label))
            {
                refused = change();
                driver.Changed();
            }
            if (refused is not null)
                Debug.LogWarning($"[UI] {label}: {refused}");
            return refused;
        }

        private void Do(string label, Action change) => Do(label, () =>
        {
            change();
            return null;
        });

        private void OpenMenu(string source, ContextMenuTarget target, Action<ContextMenu> fill) =>
            _menu.Open(new ContextMenuContext(source, Array.Empty<object>(), new ChoreoMenu(target, fill)));

        // ------------------------------------------------------------
        // Frame
        // ------------------------------------------------------------

        protected override void OnGUI()
        {
            if (Driver is { } gone && ProjectService.Assets is { } assets && assets.GuidOf(gone.Path) is null && !File.Exists(assets.FullPath(gone.Path)))
                CloseTheme();
            if (Gui.AvailableSize.x <= 1.0f || Gui.AvailableSize.y <= 1.0f)
                return;
            ChoreoUndoSource.SampleInput();
            if (Driver is { Error: null } && Shown is null)
                (_style, _state) = (Resolved.Styles.FirstOrDefault()?.Name ?? string.Empty, "Normal");
            DrawToolbar();
            float height = MathF.Max(Gui.AvailableSize.y - 2.0f, 160.0f), total = Gui.AvailableSize.x;
            float left = Math.Clamp(_leftWidth, 200.0f, MathF.Max(total * 0.4f, 200.0f));
            using (var body = Gui.ScrollArea("##ut_body", new Vector2(0.0f, height), ScrollAreaFlags.NoScrollbars))
            using (Gui.Horizontal(0.0f))
            {
                DrawLeft(left - SideTabs.StripSize, height);
                if (Gui.SplitterVertical("##ut_split_left", ref left, 200.0f, MathF.Max(total * 0.4f, 200.0f)))
                    _leftWidth = left;
                float rest = total - left - SplitterWidth;
                float center = MathF.Max(rest - _rightWidth - SplitterWidth, 160.0f);
                using (var area = Gui.ScrollArea("##ut_center", new Vector2(center, height), ScrollAreaFlags.NoScrollbars))
                {
                    if (area.IsOpen)
                        DrawPreview(new Vector2(Gui.AvailableSize.x, height));
                }
                if (Gui.SplitterVertical("##ut_split_right", ref center, 160.0f, MathF.Max(rest - SplitterWidth - 280.0f, 160.0f)))
                    _rightWidth = MathF.Max(rest - center - SplitterWidth, 280.0f);
                DrawRight(height);
            }
            _menu.OnGUI();
        }

        private void DrawToolbar()
        {
            using var canvas = Gui.Canvas("##ut_toolbar", new Vector2(Gui.AvailableSize.x, BarHeight));
            Painter draw = canvas.Draw;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, canvas.Size.x, BarHeight), Style.Color(StyleColor.ToolbarBg));
            float x = EditorToolbar.Name(draw, Icon.UITheme, AssetIndex.UIThemeColor, Driver?.Name ?? "UI Theme Editor", Driver?.Path, Driver?.HasPendingChanges == true);
            if (Driver is { Error: null } driver)
                EditorToolbar.File(draw, ref x, driver.HasPendingChanges, "the theme", driver.Apply, driver.Revert, SaveAs);
        }

        public void SaveAs()
        {
            if (Driver is not { Error: null } driver)
                return;
            int slash = driver.Path.LastIndexOf('/');
            SaveAsDialog.Open(new SaveAsRequest
            {
                Title = "Save UI Theme As",
                Context = driver.Path,
                Name = driver.Name + " copy",
                Extension = UIFiles.ThemeExtension,
                Folder = slash > 0 ? driver.Path[..slash] : AssetIndex.RootFolder,
                DrawPreview = (draw, rect) => draw.Icon(Icon.UITheme, rect.Center, 28.0f, AssetIndex.UIThemeColor),
                Commit = path => driver.SaveAs(path) ? null : "The theme couldn't be saved (see the Console)",
            });
        }

        private static CardScope Card(string title, Icon icon) => Gui.Card("##ut_card_" + title, title, icon, null, Style.Color(StyleColor.Icon));

        // ------------------------------------------------------------
        // Left: tokens and styles
        // ------------------------------------------------------------

        private void DrawLeft(float width, float height)
        {
            using (var area = Gui.ScrollArea("##ut_left", new Vector2(width, height), ScrollAreaFlags.Padded))
            {
                if (area.IsOpen)
                {
                    ChoreoGraphView.FillBackground();
                    if (Driver is { Error: null })
                    {
                        if (_leftTab is 0 or 1)
                            DrawTokens();
                        if (_leftTab is 0 or 2)
                            DrawStyles();
                        if (_leftTab is 0 or 3)
                            DrawTheme();
                    }
                }
            }
            SideTab[] tabs =
            {
                SideTab.All("Everything of this panel"),
                new SideTab("Tokens: colors, numbers and fonts with a name", Icon.Tag, new Color32(110, 190, 120, 255)) { DividerBefore = true },
                new SideTab("Styles: how an element looks", Icon.UITheme, AssetIndex.UIThemeColor),
                new SideTab("Theme: what it is based on, issues and tags", Icon.Settings, Style.Color(StyleColor.Icon)),
            };
            _leftTab = Math.Clamp(_leftTab, 0, tabs.Length - 1);
            SideTabs.Draw("##ut_left_tabs", height, TabEdge.Right, tabs, ref _leftTab);
        }

        private static UIPropertyDef DefOf(UIValueKind kind) => UICatalog.Get(kind switch
        {
            UIValueKind.Color => UIProperty.Color,
            UIValueKind.Font => UIProperty.Font,
            _ => UIProperty.X,
        });

        private void DrawTokens()
        {
            Gui.CardAction(Icon.Plus, "Add a token: a value with a name that styles and elements share");
            using CardScope card = Card("Tokens", Icon.Tag);
            if (Gui.TakeCardAction())
                OpenMenu("ui.addtoken", new ContextMenuTarget(Icon.Tag, "Add Token"), menu =>
                {
                    menu.Item("Color...", Icon.Sphere, () => PromptToken(UIValueKind.Color));
                    menu.Item("Number...", Icon.Data, () => PromptToken(UIValueKind.Number), tooltip: "A size, a distance or how round corners are");
                    menu.Item("Font...", Icon.Font, () => PromptToken(UIValueKind.Font));
                });
            foreach (UIValueKind kind in new[] { UIValueKind.Color, UIValueKind.Number, UIValueKind.Font })
            {
                UITokenData[] tokens = Resolved.Tokens.Where(t => t.Kind == kind).ToArray();
                if (tokens.Length == 0)
                    continue;
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label(kind == UIValueKind.Color ? "Colors" : kind == UIValueKind.Number ? "Numbers" : "Fonts");
                foreach (UITokenData token in tokens)
                    DrawToken(token);
            }
        }

        private void DrawToken(UITokenData token)
        {
            bool own = Data.Tokens.Contains(token), layered = Resolved.Chain.Skip(1).Any(t => t.Token(token.Name) is not null);
            ChoreoRowMarks marks = new()
            {
                Own = own && layered,
                Tooltip = "Differs from the theme it is based on",
                Revert = () => Do($"Revert {token.Name}", () => { Data.Tokens.Remove(token); }),
                Menu = () => TokenMenu(token, own),
            };
            UIFields.Marked(marks, () =>
            {
                UIPropertyDef def = DefOf(token.Kind);
                if (!_fields.Value($"ut.token/{token.Name}", def with { Name = "token_" + token.Name }, token.Name, token.Value, out JsonNode? edited) || edited is null)
                    return;
                Do($"Set {token.Name}", () =>
                {
                    if (own)
                        return UIThemeEdit.SetToken(token, edited);
                    return UIThemeEdit.AddToken(Data, token.Name, token.Kind, edited, out _);
                });
            });
            Gui.Tooltip((token.Description.Length > 0 ? token.Description + "\n" : string.Empty) + (own ? "Right-click to rename or remove it" : "From the theme it is based on. A change makes one here"));
        }

        private void TokenMenu(UITokenData token, bool own) => OpenMenu("ui.themetoken", new ContextMenuTarget(Icon.Tag, token.Name), menu =>
        {
            List<(UIStyleData Style, string State, string Property)> uses = Data.UsesOfToken(token.Name).ToList();
            menu.Item("Rename...", Icon.Font, () => RenameDialog.Open(new RenameRequest
            {
                Title = "Rename Token",
                Context = $"in {Driver!.Name}",
                Name = token.Name,
                DrawPreview = (draw, rect) => draw.Icon(Icon.Tag, rect.Center, 28.0f, Style.Color(StyleColor.Icon)),
                Validate = name => name.Trim().Length == 0 ? "Enter a name" : Data.Tokens.Any(t => t != token && t.Name == name.Trim()) ? "This name is taken" : null,
                Commit = name => Do($"Rename {token.Name}", () => UIThemeEdit.RenameToken(Data, token, name)),
            }), enabled: own, tooltip: "Styles and documents that use it follow");
            menu.List("Used By", uses.Select(u => new ContextMenu.ListItem($"{u.Style.Name}: {u.Property}", Icon.UITheme, () => (_style, _state) = (u.Style.Name, u.State), Hint: u.State == "Normal" ? null : u.State)).ToList());
            menu.Separator();
            menu.Item("Remove Token", Icon.Trash, () => Do($"Remove {token.Name}", () => { Data.Tokens.Remove(token); }), enabled: own && uses.Count == 0,
                tooltip: !own ? "It belongs to the theme this one is based on" : uses.Count > 0 ? "Styles still use it" : null);
        });

        private void PromptToken(UIValueKind kind) => Prompt("Create Token", kind.ToString(), Icon.Tag, name => Data.Tokens.Any(t => t.Name == name),
            name => Do($"Add Token {name}", () => UIThemeEdit.AddToken(Data, name, kind, null, out _)));

        private void Prompt(string title, string wanted, Icon icon, Func<string, bool> taken, Func<string, string?> create) => CreateDialog.Open(new CreateRequest
        {
            Title = title,
            Context = $"in {Driver!.Name}",
            Name = CreateDialog.FreeName(wanted, taken),
            DrawPreview = (draw, rect) => draw.Icon(icon, rect.Center, 28.0f, AssetIndex.UIThemeColor),
            Validate = name => name.Trim().Length == 0 ? "Enter a name" : name.Trim()[0] == UICatalog.TokenMark ? "A name can't start with $" : taken(name.Trim()) ? "This name is taken" : null,
            Commit = name => create(name.Trim()),
        });

        private void DrawStyles()
        {
            Gui.CardAction(Icon.Plus, "Add a style, based on the one that is shown");
            using CardScope card = Card("Styles", Icon.UITheme);
            if (Gui.TakeCardAction())
                PromptStyle(_style);
            UIStyleData[] styles = Resolved.Styles.OrderBy(s => s.Name, StringComparer.Ordinal).ToArray();
            _styleRows.Draw(styles.Select(s => new Row(s.Name, UILook.IconOf(s.Preview), UILook.ColorOf(s.Preview), s.BasedOn, s.Name == _style, !Data.Styles.Contains(s),
                Tooltip: Data.Styles.Contains(s) ? s.BasedOn.Length > 0 ? $"Based on {s.BasedOn}" : null : "From the theme it is based on. A change makes one here")).ToList(), 16);
            int picked = Math.Max(_styleRows.Clicked, Math.Max(_styleRows.IconClicked, _styleRows.RightClicked));
            if (picked >= 0 && styles[picked].Name != _style)
                (_style, _state) = (styles[picked].Name, "Normal");
            if (_styleRows.RightClicked < 0)
                return;
            UIStyleData style = styles[_styleRows.RightClicked];
            bool own = Data.Styles.Contains(style);
            OpenMenu("ui.themestyle", new ContextMenuTarget(Icon.UITheme, style.Name), menu =>
            {
                menu.Item("Rename...", Icon.Font, () => RenameDialog.Open(new RenameRequest
                {
                    Title = "Rename Style",
                    Context = $"in {Driver!.Name}",
                    Name = style.Name,
                    DrawPreview = (draw, rect) => draw.Icon(Icon.UITheme, rect.Center, 28.0f, AssetIndex.UIThemeColor),
                    Validate = name => name.Trim().Length == 0 ? "Enter a name" : Data.Styles.Any(s => s != style && s.Name == name.Trim()) ? "This name is taken" : null,
                    Commit = name => Do($"Rename {style.Name}", () =>
                    {
                        string? refused = UIThemeEdit.RenameStyle(Data, style, name);
                        if (refused is null)
                            _style = style.Name;
                        return refused;
                    }),
                }), enabled: own, tooltip: "Documents that use it follow");
                menu.Item("Create Style from It...", Icon.Plus, () => PromptStyle(style.Name));
                menu.Separator();
                bool based = Data.Styles.Any(s => s.BasedOn == style.Name);
                menu.Item("Remove Style", Icon.Trash, () => Do($"Remove {style.Name}", () => { Data.Styles.Remove(style); }), enabled: own && !based,
                    tooltip: !own ? "It belongs to the theme this one is based on" : based ? "Other styles are based on it" : null);
            });
        }

        private void PromptStyle(string basedOn) => Prompt("Create Style", basedOn.Length > 0 ? $"{basedOn.Split('.')[0]}.New" : "Style", Icon.UITheme, name => Data.Styles.Any(s => s.Name == name), name =>
        {
            string? refused = Do($"Add Style {name}", () => UIThemeEdit.AddStyle(Data, Resolved, name, basedOn, UIElementType.Button, out _));
            if (refused is null)
                (_style, _state) = (name, "Normal");
            return refused;
        });

        private void DrawTheme()
        {
            using (Card("Theme", Icon.Settings))
            {
                if (_fields.Asset("ut.based", "Based On", "uitheme", Data.BasedOn, out string based, choice => choice.Guid != Driver!.Guid))
                    Do("Set Based On", () => { Data.BasedOn = based; });
                Gui.Tooltip("Tokens and styles it doesn't have come from that theme");
            }
            List<UIIssue> issues = Driver!.Issues();
            using (Card(issues.Count == 0 ? "Issues" : $"Issues ({issues.Count})", issues.Count == 0 ? Icon.Info : Icon.Warning))
            {
                if (issues.Count == 0)
                    ChoreoFields.Wrapped("##no_issues", "Nothing wrong found", Style.Color(StyleColor.TextDim));
                foreach (UIIssue issue in issues.Take(20))
                    ChoreoFields.Wrapped("##issue_" + issue, issue.ToString(), issue.Error ? ChoreoGraphView.IssueColor : Style.Color(StyleColor.IconWarning));
            }
            if (ProjectService.Assets is { } assets)
                using (Card("Tags", Icon.Tag))
                    _tags.OnDraftGUI(assets.Tags, assets.Index, Driver.Tags);
        }

        // ------------------------------------------------------------
        // Middle: the style in its states
        // ------------------------------------------------------------

        private List<string> States()
        {
            List<string> states = new() { "Normal" };
            UIElementType type = Shown?.Preview ?? UIElementType.Button;
            bool control = type is UIElementType.Button or UIElementType.Slider or UIElementType.Toggle or UIElementType.Input;
            foreach (string state in UICatalog.BuiltInStates)
                if (state == "Checked" ? type == UIElementType.Toggle : control || state is "Hover" or "Disabled")
                    states.Add(state);
            states.AddRange(Resolved.StyleChain(_style).SelectMany(s => s.States.Keys).Where(s => !states.Contains(s)).Distinct().ToArray());
            return states;
        }

        // Two columns: the name of the state, and the element in it.
        private UIDocumentData Sample(List<string> states)
        {
            UIElementType type = Shown?.Preview ?? UIElementType.Button;
            UIDocumentData made = new() { Scaling = UIScaling.FixedPixels };
            JsonObject Fit(float gap) => new() { ["WidthMode"] = "Fit", ["HeightMode"] = "Fit", ["Gap"] = gap };
            UIElementData list = new() { Type = UIElementType.Column, Values = Fit(18.0f) };
            (list.Values["AnchorX"], list.Values["AnchorY"]) = ("Center", "Center");
            foreach (string state in states)
            {
                UIElementData row = new() { Type = UIElementType.Row, Values = Fit(20.0f) };
                row.Values["Align"] = "Center";
                row.Children.Add(new UIElementData { Type = UIElementType.Text, Values = new JsonObject { ["Text"] = UILook.NameOf(state), ["Width"] = 90.0f, ["HeightMode"] = "Fit", ["FontSize"] = 15.0f, ["TextAlign"] = "End", ["Color"] = "#9a9a9a" } });
                UIElementData shown = UIEdit.Create(made, type);
                (shown.Id, shown.Style) = ("shown_" + state, _style);
                switch (type)
                {
                    case UIElementType.Text:
                        shown.Values["Text"] = "The quick brown fox";
                        break;
                    case UIElementType.Button:
                        shown.Values["Text"] = "Button";
                        (shown.Values["Width"], shown.Values["Height"]) = (220.0f, 56.0f);
                        break;
                    case UIElementType.Input:
                        (shown.Values["Text"], shown.Values["Width"], shown.Values["Height"]) = ("Typed text", 260.0f, 48.0f);
                        break;
                    case UIElementType.Row or UIElementType.Column or UIElementType.Canvas or UIElementType.Grid or UIElementType.Stack or UIElementType.Scroll or UIElementType.List or UIElementType.Document or UIElementType.Image:
                        shown.Values["WidthMode"] = shown.Values["HeightMode"] = null;
                        shown.Values.Remove("WidthMode");
                        shown.Values.Remove("HeightMode");
                        (shown.Values["Width"], shown.Values["Height"]) = (260.0f, 100.0f);
                        break;
                    case UIElementType.Progress or UIElementType.Slider:
                        shown.Values["Width"] = 260.0f;
                        shown.Values["Value"] = 0.6f;
                        break;
                }
                row.Children.Add(shown);
                list.Children.Add(row);
            }
            made.Root.Children.Add(list);
            return made;
        }

        private void DrawPreview(Vector2 size)
        {
            using CanvasScope canvas = Gui.Canvas("##ut_preview", size);
            Painter draw = canvas.Draw;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, size.x, size.y), Style.Color(StyleColor.AreaBg));
            if (Driver is not { Error: null })
            {
                draw.Text(new Vector2(14.0f, 12.0f), Style.Color(StyleColor.TextDim), Driver?.Error ?? "Open a UI Theme (.xut): double-click one in the Navigator, or use Create UI Theme");
                return;
            }
            UpdateView(size);
            if (_view == 0 || _ui is null)
                return;
            draw.ExternalImage(_view, Rect.FromXYWH(0.0f, 0.0f, size.x, size.y));
            CanvasInput input = canvas.ReadInput();
            foreach (string state in _shownStates)
            {
                if (_ui.FindById("shown_" + state) is not { } shown)
                    continue;
                UIElementInfo info = shown.Info;
                Rect box = Rect.FromXYWH(info.X - 116.0f, info.Y - 6.0f, info.Width + 122.0f, info.Height + 12.0f);
                bool over = input.Hovered && box.Contains(input.MousePosition);
                if (state == _state || over)
                    draw.Rect(box, state == _state ? Style.Color(StyleColor.Accent) : Style.Color(StyleColor.Border), 3.0f, state == _state ? 1.5f : 1.0f);
                if (over && input.Has(CanvasInputFlags.LeftPressed))
                    _state = state;
            }
        }

        private void UpdateView(Vector2 size)
        {
            int w = Math.Clamp((int)size.x, 16, 4096), h = Math.Clamp((int)size.y, 16, 4096);
            if (SceneViews.HasRenderer() == 0)
                return;
            if (_view == 0)
                _view = SceneViews.Create(w, h);
            else if (w != _viewWidth || h != _viewHeight)
                SceneViews.Resize(_view, w, h);
            (_viewWidth, _viewHeight) = (w, h);
            if (_view == 0)
                return;
            SceneViews.SetFlags(_view, SceneViews.FlagHideTestScene | SceneViews.FlagHideSceneDraws);
            SceneViews.Camera camera = default;
            camera.Target = new Vector3(0.0f, 0.0f, 1.0f);
            camera.Up = new Vector3(0.0f, 1.0f, 0.0f);
            (camera.FovY, camera.NearZ, camera.FarZ) = (1.0f, 0.1f, 10.0f);
            camera.ClearColor = new Color(0.2f, 0.2f, 0.2f, 1.0f);
            SceneViews.SetCamera(_view, &camera);
            List<string> states = States();
            if (_shown == (Driver!.Version, _style, states.Count) && _ui is not null)
                return;
            UIDocumentData sample = Sample(states);
            if (_ui is null)
                _ui = UIView.Create(sample, Resolved, new UIViewOptions { Target = _view, Preview = true, Scale = 1.0f, Find = UIAssetReader.Document });
            else
                _ui.Rebuild(sample, Resolved);
            foreach (string state in states)
                if (_ui.FindById("shown_" + state) is { } shown)
                    _ui.ShowState(shown, state);
            (_shown, _shownStates) = ((Driver.Version, _style, states.Count), states);
        }

        // ------------------------------------------------------------
        // Right: the values of a state
        // ------------------------------------------------------------

        private void DrawRight(float height)
        {
            bool ready = Driver is { Error: null } && Shown is not null;
            SideTab[] tabs =
            {
                SideTab.All("Everything of the style"),
                new SideTab("Colors", Icon.UITheme, AssetIndex.UIThemeColor) { DividerBefore = true, Enabled = ready },
                new SideTab("Shape: corners, outline and padding", Icon.Rect, UILook.BasicColor) { Enabled = ready },
                new SideTab("Text", Icon.UIText, new Color32(110, 190, 120, 255)) { Enabled = ready },
                new SideTab("Effects: gradient, shadow, blur and mask", Icon.Effects, new Color32(230, 130, 180, 255)) { Enabled = ready },
                new SideTab("Motion: how it gets from one state to another", Icon.Wave, new Color32(170, 140, 230, 255)) { Enabled = ready },
                new SideTab("Used By: the elements with this style", Icon.Link, Style.Color(StyleColor.Icon)) { DividerBefore = true, Enabled = ready },
            };
            _rightTab = Math.Clamp(_rightTab, 0, tabs.Length - 1);
            SideTabs.Draw("##ut_right_tabs", height, TabEdge.Left, tabs, ref _rightTab);
            using ScrollAreaScope area = Gui.ScrollArea("##ut_right", new Vector2(0.0f, height), ScrollAreaFlags.Padded);
            if (!area.IsOpen)
                return;
            ChoreoGraphView.FillBackground();
            if (!ready)
                return;
            UIStyleData style = Shown!;
            DrawHeader(style);
            if (_rightTab is 0 or 1)
                Rows(style, "Colors", Icon.UITheme, UIPropertyCard.Colors, UIPropertyCard.Image);
            if (_rightTab is 0 or 2)
                Rows(style, "Shape", Icon.Rect, UIPropertyCard.Shape, UIPropertyCard.Layout, UIPropertyCard.Value);
            if (_rightTab is 0 or 3)
                Rows(style, "Text", Icon.UIText, UIPropertyCard.Text);
            if (_rightTab is 0 or 4)
                Rows(style, "Effects", Icon.Effects, UIPropertyCard.Effects);
            if (_rightTab is 0 or 5)
            {
                Rows(style, "Motion", Icon.Wave, UIPropertyCard.Motion);
                DrawTransition(style);
            }
            if (_rightTab is 0 or 6)
                DrawUsedBy(style);
        }

        // The style as this theme's own: made when the shown one belongs to the theme it is based on.
        private UIStyleData Mine(UIStyleData style)
        {
            if (Own is { } own)
                return own;
            UIStyleData made = new() { Name = style.Name, BasedOn = style.BasedOn, Preview = style.Preview, Transition = style.Transition?.Clone(), Values = style.Values.DeepClone().AsObject() };
            foreach ((string state, JsonObject values) in style.States)
                made.States[state] = values.DeepClone().AsObject();
            foreach ((string state, UITransitionData transition) in style.StateTransitions)
                made.StateTransitions[state] = transition.Clone();
            Data.Styles.Add(made);
            return made;
        }

        private void DrawHeader(UIStyleData style)
        {
            Gui.CardAction(Icon.Plus, "Add a state of your own, such as Low, that a value turns on");
            using CardScope card = Gui.Card("##ut_header", style.Name, UILook.IconOf(style.Preview), null, UILook.ColorOf(style.Preview));
            if (Gui.TakeCardAction())
                Prompt("Create State", "Low", Icon.UITheme, name => States().Contains(name) || UICatalog.TryState(name, out _), name =>
                {
                    string? refused = Do($"Add State {name}", () => UIThemeEdit.Set(Resolved, Mine(style), name, nameof(UIProperty.Color), "#ff5040"));
                    if (refused is null)
                        _state = name;
                    return refused;
                });
            if (Own is null)
                ChoreoFields.Wrapped("##ut_based", "From the theme it is based on. A change makes one here.", Style.Color(StyleColor.TextDim));
            if (UIFields.Pick("BasedOn", "Based On", style.BasedOn.Length > 0 ? style.BasedOn : "None", Icon.UITheme, AssetIndex.UIThemeColor, "Values it doesn't set come from that style"))
                OpenMenu("ui.basedon", new ContextMenuTarget(Icon.UITheme, "Based On", style.Name), menu =>
                {
                    menu.Item("None", Icon.None, () => Do("Clear Based On", () => UIThemeEdit.SetBasedOn(Resolved, Mine(style), string.Empty)));
                    menu.List("Styles", Resolved.Styles.Where(s => s.Name != style.Name && Resolved.StyleChain(s.Name).All(c => c.Name != style.Name)).OrderBy(s => s.Name, StringComparer.Ordinal)
                        .Select(s => new ContextMenu.ListItem(s.Name, UILook.IconOf(s.Preview), () => Do("Set Based On", () => UIThemeEdit.SetBasedOn(Resolved, Mine(style), s.Name)))).ToList(), 12);
                });
            UIElementType[] types = UICatalog.Types.ToArray();
            if (ChoreoFields.Combo("Made For", Array.IndexOf(types, style.Preview), types.Select(UILook.NameOf).ToArray(), out int type))
                Do("Set Made For", () => { Mine(style).Preview = types[type]; });
            Gui.Tooltip("The element it is shown with here, and offered first for");
            List<string> states = States();
            if (!states.Contains(_state))
                _state = "Normal";
            for (int i = 0; i < states.Count; i += 6)
            {
                string[] line = states.Skip(i).Take(6).ToArray();
                using CanvasScope canvas = Gui.Canvas("##ut_states" + i, new Vector2(MathF.Max(Gui.AvailableSize.x, 160.0f), 24.0f));
                int at = Array.IndexOf(line, _state), picked = UIFields.Radios(canvas.Draw, Rect.FromXYWH(0.0f, 0.0f, canvas.Size.x, RowHeight), at, line.Select(UILook.NameOf).ToArray(), "Edits how it looks in this state");
                if (picked != at)
                    _state = line[picked];
            }
        }

        private void Rows(UIStyleData style, string title, Icon icon, params UIPropertyCard[] cards)
        {
            UIPropertyDef[] defs = UICatalog.Properties.Where(p => cards.Contains(p.Card) && p.Has(UIPropertyFlags.Styled) && p.IsFor(style.Preview) && !p.Has(UIPropertyFlags.Internal)).ToArray();
            if (defs.Length == 0)
                return;
            using (Card(title, icon))
                foreach (UIPropertyDef def in defs)
                    DrawRow(style, def);
        }

        private void DrawRow(UIStyleData style, UIPropertyDef def)
        {
            bool own = style.FindValues(_state)?[def.Name] is not null;
            JsonNode? node = Resolved.SourceOf(style.Name, _state, def.Name)?.Value ?? Resolved.SourceOf(style.Name, "Normal", def.Name)?.Value;
            UIValue value = node is not null && Resolved.TryRead(def, node, out UIValue read, out _) ? read : UICatalog.DefaultOf(style.Preview, def.Id);
            node ??= def.IsText ? null : UICatalog.Write(def, value);
            string state = _state;
            void Set(JsonNode? to) => Do(to is null ? $"Revert {def.Label}" : $"Set {def.Label}", () => UIThemeEdit.Set(Resolved, Mine(style), state, def.Name, to));
            void Menu() => OpenMenu("ui.stylevalue", new ContextMenuTarget(Icon.Tag, def.Label, style.Name), menu =>
            {
                menu.Item("Revert", Icon.Undo, () => Set(null), enabled: own, tooltip: _state != "Normal" ? "Back to Normal" : style.BasedOn.Length > 0 ? $"Back to {style.BasedOn}" : "Back to the default");
                if (UICatalog.TokenOf(def, node) is not null)
                    menu.Item("Custom", Icon.None, () => Set(UICatalog.Write(def, value)), tooltip: "A value of its own");
                menu.List("Use Token", UIFields.Tokens(def, Resolved, Set), 12);
            });
            ChoreoRowMarks marks = new()
            {
                Own = own && (_state != "Normal" || style.BasedOn.Length > 0),
                Tooltip = _state != "Normal" ? "Set for this state" : $"Differs from {style.BasedOn}",
                Revert = () => Set(null),
                Menu = Menu,
            };
            UIFields.Marked(marks, () =>
            {
                if (UICatalog.TokenOf(def, node) is { } token)
                {
                    if (UIFields.Token(def, def.Label, token, Resolved))
                        Menu();
                }
                else if (_fields.Value($"ut.{style.Name}.{_state}/{def.Name}", def, def.Label, node, out JsonNode? edited))
                    Set(edited);
            });
        }

        private void DrawTransition(UIStyleData style)
        {
            bool normal = _state == "Normal";
            UITransitionData? inherited = Resolved.StyleChain(style.Name).Select(s => s.Transition).FirstOrDefault(t => t is not null);
            UITransitionData? own = normal ? style.Transition : style.StateTransitions.GetValueOrDefault(_state);
            UITransitionData shown = own ?? inherited ?? new UITransitionData { Seconds = 0.0f };
            string state = _state;
            using CardScope card = Card(normal ? "Transition" : $"Transition to {UILook.NameOf(_state)}", Icon.Clock);
            void Change(string what, Action<UITransitionData> change) => Do($"Set Transition {what}", () =>
            {
                UIStyleData mine = Mine(style);
                UITransitionData made = shown.Clone();
                change(made);
                if (normal)
                    mine.Transition = made;
                else
                    mine.StateTransitions[state] = made;
            });
            ChoreoRowMarks marks = new()
            {
                Own = own is not null && (!normal || style.BasedOn.Length > 0),
                Tooltip = normal ? $"Differs from {style.BasedOn}" : "Set for this state",
                Revert = () => Do("Revert Transition", () =>
                {
                    if (normal)
                        Mine(style).Transition = null;
                    else
                        Mine(style).StateTransitions.Remove(state);
                }),
            };
            UIPropertyDef seconds = UICatalog.Get(UIProperty.Opacity) with { Name = "Seconds", Label = "Seconds", Minimum = 0.0f, Maximum = 60.0f };
            UIFields.Marked(marks, () =>
            {
                if (_fields.Value("ut.seconds/Seconds", seconds, "Seconds", shown.Seconds, out JsonNode? time) && UICatalog.TryNumber(time, out float to))
                    Change("Seconds", t => t.Seconds = to);
            });
            Gui.Tooltip("How long its values take to get there. 0 = at once");
            if (_fields.Value("ut.delay/Delay", seconds with { Name = "Delay" }, "Delay", shown.Delay, out JsonNode? delay) && UICatalog.TryNumber(delay, out float wait))
                Change("Delay", t => t.Delay = wait);
            if (ChoreoFields.Pick("Ease", shown.Ease, Enum.GetNames<EaseType>(), out EaseType ease))
                Change("Ease", t => t.Ease = ease);
        }

        private void DrawUsedBy(UIStyleData style)
        {
            int version = HashCode.Combine(Environment.TickCount / 2000, Driver!.Version);
            if (_usedFor != style.Name || _usedVersion != version)
                (_usedBy, _usedFor, _usedVersion) = (UIThemeDriver.UsedBy(Driver.Guid, e => e.Style == style.Name), style.Name, version);
            using CardScope card = Card($"Used By ({_usedBy.Count})", Icon.Link);
            if (_usedBy.Count == 0)
            {
                ChoreoFields.Wrapped("##unused", "No UI Document uses this style", Style.Color(StyleColor.TextDim));
                return;
            }
            _usedRows.Draw(_usedBy.Select(u => new Row(u.Element, Icon.UIDocument, AssetIndex.UIDocumentColor, Path.GetFileNameWithoutExtension(u.Path), Tooltip: $"{u.Path}\nDouble-click to open it")).ToList(), 12);
            if (_usedRows.DoubleClicked >= 0)
                UIDesignerPanel.Open(_usedBy[_usedRows.DoubleClicked].Path);
        }
    }
}
