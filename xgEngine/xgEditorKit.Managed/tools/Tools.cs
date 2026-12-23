// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using xg.imui;
using xg.math;

namespace xg.editor
{
    public enum ToolCommandKind
    {
        Tool,
        Button,
        Toggle,
    }

    // Something Tools can run: an activatable tool, a button or a toggle. On is null for buttons.
    public sealed record ToolCommand(string Key, string Label, ToolCommandKind Kind, string Category, string Group, string Description, bool OpensUI,
        ToolUsability Usability, bool? On);

    // The editor's tool system, a managed subsystem (Subsystem.Get<Tools>()): registers [EditorTool] classes and
    // [ToolButton]/[ToolToggle] methods from the editor's assemblies and from a project's editor scripts. Selection calls
    // NotifySelection on every change; Tools then asks every tool (and every control validator) what it can do with the
    // selection. Many tools can be usable, but only one is active: the user picks it in the Tools ribbon, and the active
    // tool receives the tool events and drives the editor's behaviour (its GUI, gizmo and pointer handling).
    // When the active tool stops being usable, the default tool ([EditorTool(ActiveByDefault = true)]) takes over.
    // Tools that don't implement IActivatableTool are passive (selection only, no ribbon item). Panel tools ([PanelTool]
    // IPanelTool panels) are passive tools listed under View > Tool Windows, where the ribbon opens or toggles them.
    // Every [EditorTool] and [InspectorTool] has exactly one instance, created here. Tools are presentation: their data
    // lives in drivers (IToolDriver) that the selection (ToolSelection, Selection.Current or a locked Inspector's) creates
    // and disposes, never here.
    public sealed class Tools : ISubsystem
    {
        private sealed class PanelTypeEntry
        {
            public required Type Type;
            public required PanelToolAttribute Attribute;
            public required int Order;
            public ComponentIcon Icon;
        }

        private sealed class ToolEntry
        {
            public required ITool Tool;
            public required EditorToolAttribute Attribute;
            public required int Order;
            public ToolGUIAttribute? GuiAttribute;
            public ToolUsability Usability = ToolUsability.Usable;
            public bool Active;
            public NonCompactAttribute? NonCompact;
            public ComponentIcon? CompactIcon;
            public ComponentIcon Icon;
            public ComponentIcon GuiIcon;
        }

        private sealed class ControlEntry
        {
            public required MethodInfo Method;
            public required object? Target;
            public required string Label;
            public required string Key;
            public required bool IsToggle;
            public required ToolLayoutAttribute Layout;
            public required string Category;
            public required string Group;
            public required int Order;
            public MethodInfo? Validator;
            public MethodInfo? StateGetter;
            public MethodInfo? HintGetter;
            public NameHint? Hint;
            public ToolUsability Usability = ToolUsability.Usable;
            public bool State;
            public NonCompactAttribute? NonCompact;
            public ComponentIcon? CompactIcon;
            public ComponentIcon Icon;
        }

        private readonly struct Entry
        {
            public Entry(string category, string group, int priority, int order, RibbonItem item)
            {
                Category = category;
                Group = group;
                Priority = priority;
                Order = order;
                Item = item;
            }

            public string Category { get; }
            public string Group { get; }
            public int Priority { get; }
            public int Order { get; }
            public RibbonItem Item { get; }
        }

        private sealed class ContextMenuEntry
        {
            public required MethodInfo Method;
            public required object? Target;
            public required string Label;
            public required string Tooltip;
            public required string Key;
            public required bool IsToggle;
            public required string Category;
            public required string Group;
            public required int Order;
            public MethodInfo? Validator;
            public ToolUsability Usability = ToolUsability.Usable;
            public ComponentIcon Icon;
            public bool HasSeparator = false;
            public bool AllowLocked;
            public string[]? Sources;
        }
        private const string DefaultCategory = "Tools";
        private const string DefaultGroup = "General";

        private readonly List<ToolEntry> _tools = new();
        private readonly List<ControlEntry> _controls = new();
        private readonly List<(MethodInfo Method, ToolGUIAttribute Placement, int Order, ComponentIcon Icon)> _guiControls = new();
        private readonly List<ContextMenuEntry> _contextMenuEntries = new();
        private readonly List<PanelTypeEntry> _panelTypes = new();
        private readonly List<(IInspectorTool Tool, InspectorToolAttribute Attribute, int Order)> _inspectorTools = new();
        private readonly List<IPanelTool> _panels = new();
        private readonly List<(IContextMenuTool Tool, int Order)> _menuTools = new();
        private readonly List<SettingsPageEntry> _settingsPages = new();
        private readonly HashSet<IPanelTool> _seenOpen = new();
        private ToolEntry? _active;
        private readonly Dictionary<string, ToolCategoryAttribute> _categories = new();
        private readonly Dictionary<(string, string), ToolGroupAttribute> _groups = new();
        private readonly HashSet<Assembly> _assemblies = new();
        private readonly HashSet<string> _reported = new();
        private object[] _selection = Array.Empty<object>();
        private int _order;

        // The editor's undo recorder (UndoSystem once the editor installs it); every state change made by tools goes through it.
        public IUndoRecorder Undo { get; set; } = NullUndoRecorder.Instance;

        // Replace with a persistent store to keep toggle states between sessions.
        public IToolToggleStore ToggleStore { get; set; } = new MemoryToolToggleStore();

        // Increments whenever tools or controls are added or removed; hosts rebuild their ribbon when it changes.
        public int Version { get; private set; }

        public object[] CurrentSelection => _selection;
        public int ToolCount => _tools.Count;
        public int ControlCount => _controls.Count;
        // The one active tool, or null.
        public ITool? ActiveTool => _active?.Tool;

        public T? GetTool<T>() where T : class, ITool => _tools.Select(e => e.Tool).OfType<T>().FirstOrDefault();

        // Registered instances of panel tools (any type), e.g. every open or hidden Inspector.
        public IReadOnlyList<IPanelTool> PanelInstances => _panels;

        // The Inspector tools (one instance each), the ones tried first come first. Every Inspector draws these same
        // instances with its own selection, drivers and view state.
        public IReadOnlyList<IInspectorTool> InspectorTools { get; private set; } = Array.Empty<IInspectorTool>();

        // The Project Settings pages, in dialog order: pages without a group by Priority, then each group (ordered by its
        // lowest Priority) with its pages by Priority, ties in registration order.
        public IReadOnlyList<SettingsPageEntry> SettingsPages { get; private set; } = Array.Empty<SettingsPageEntry>();

        // Every context menu tool: the tools above and the open panel tools that implement IContextMenuTool, plus one
        // instance of each other concrete IContextMenuTool class, lowest ContextMenuPriority first.
        public IReadOnlyList<IContextMenuTool> ContextMenuTools
        {
            get
            {
                List<(IContextMenuTool Tool, int Order)> all = new();
                foreach (ToolEntry entry in _tools)
                    if (entry.Tool is IContextMenuTool tool)
                        all.Add((tool, entry.Order));
                foreach (var inspector in _inspectorTools)
                    if (inspector.Tool is IContextMenuTool tool)
                        all.Add((tool, inspector.Order));
                for (int i = 0; i < _panels.Count; i++)
                    if (_panels[i] is IContextMenuTool tool)
                        all.Add((tool, int.MaxValue / 2 + i));
                all.AddRange(_menuTools);
                return all.OrderBy(t => t.Tool.ContextMenuPriority).ThenBy(t => t.Order).Select(t => t.Tool).Distinct().ToArray();
            }
        }

        public void DrawContextMenuEntries(ContextMenu menu, ContextMenuContext context)
        {            
            foreach (ContextMenuEntry ctxMenu in _contextMenuEntries.OrderBy(ctx => ctx.Order))
            {
                if (ctxMenu.Sources is { } sources && !sources.Any(s => context.Source == s || context.Source.StartsWith(s + ".", StringComparison.Ordinal)))
                    continue;
                MethodInfo? validator = ctxMenu.Validator;
                ctxMenu.Usability = validator is null
                    ? ToolUsability.Usable
                    : SafeUsability(ctxMenu.Key, () => (ToolUsability)validator.Invoke(validator.IsStatic ? null : ctxMenu.Target, null)!);

                if (ctxMenu.Usability == ToolUsability.Usable && !ctxMenu.AllowLocked && ActorEditorState.AnyLockedInHierarchy(context.Targets))
                    continue;
                if(ctxMenu.Usability == ToolUsability.Usable)
                {
                    if (ctxMenu.HasSeparator)
                        menu.Separator();
                    menu.Item(ctxMenu.Label, ctxMenu.Icon.Icon, () => { using (Undo.Group(ctxMenu.Label)) ctxMenu.Method.Invoke(null, null); }, ContextMenu.EntryType.Button, true, ctxMenu.Tooltip,
                        ContextMenu.ShortcutOf(ctxMenu.Key));
                }
            }
        }

        // Keyboard shortcuts of the registered tools, controls and panel tools.
        public Shortcuts Shortcuts { get; }

        public Tools()
        {
            Shortcuts = new Shortcuts(this);
            _categories[PanelTools.Category] = new ToolCategoryAttribute(PanelTools.Category)
            {
                Icon = "View",
                Priority = 1000,
                Tooltip = "Tool windows: open, show or hide editor panels",
            };
            _groups[(PanelTools.Category, PanelTools.Group)] = new ToolGroupAttribute(PanelTools.Category, PanelTools.Group)
            {
                Width = 170.0f,
                Tooltip = "Toggles show or hide a window; buttons open another instance",
            };
        }

        // ------------------------------------------------------------
        // Subsystem
        // ------------------------------------------------------------
        public void Initialize()
        {
            int tools = _tools.Count;
            int controls = _controls.Count;
            foreach (Assembly assembly in TypeBridge.EditorContext.Assemblies.ToArray())
                RegisterAssembly(assembly, false);
            Debug.Log($"[Tools] registered {_tools.Count - tools} tool(s), {_controls.Count - controls} control(s)");
            ActivateDefault();
            SyncSelection();
        }

        public void Update(float dt) => Tick();

        public void Shutdown()
        {
            SetActive(null);
            foreach (ToolEntry entry in _tools)
                if (entry.Tool is IDisposable disposable)
                    Safe(entry.Attribute.Name, disposable.Dispose);
            foreach (var inspectorTool in _inspectorTools)
                if (inspectorTool.Tool is IDisposable disposable)
                    Safe(inspectorTool.Attribute.Name, disposable.Dispose);
            _tools.Clear();
            _controls.Clear();
            _guiControls.Clear();
            _panelTypes.Clear();
            _inspectorTools.Clear();
            InspectorTools = Array.Empty<IInspectorTool>();
            foreach (SettingsPageEntry page in _settingsPages)
                if (page.Page is IDisposable disposable)
                    Safe(page.Name, disposable.Dispose);
            _settingsPages.Clear();
            SettingsPages = Array.Empty<SettingsPageEntry>();
            _panels.Clear();
            _seenOpen.Clear();
            _categories.Clear();
            _groups.Clear();
            _assemblies.Clear();
            Version++;
        }

        // Per-frame upkeep (called by the Tools panel): drops selection items that are no longer valid, picks up new
        // panel-tool instances (and gives them the selection), forgets unregistered ones, and unregisters closed extra
        // instances (here, never inside their own close callback).
        public void Tick()
        {
            Selection.Validate();
            SyncPanels();
        }

        private void SyncPanels()
        {
            IReadOnlyList<Panel> registered = ImUI.RegisteredPanels;
            foreach (Panel panel in registered.ToArray())
            {
                if (panel is not IPanelTool tool)
                    continue;
                if (!_panels.Contains(tool))
                {
                    _panels.Add(tool);
                    Safe(panel.GetType().Name, () => tool.OnSelectItems(_selection));
                }
                if (panel.IsOpen)
                    _seenOpen.Add(tool);
                else if (tool.InstanceIndex > 0 && _seenOpen.Contains(tool))
                    panel.Unregister();
            }
            for (int i = _panels.Count - 1; i >= 0; --i)
            {
                if (_panels[i] is not Panel panel || !registered.Contains(panel))
                {
                    _seenOpen.Remove(_panels[i]);
                    _panels.RemoveAt(i);
                }
            }
        }

        // ------------------------------------------------------------
        // Registration
        // ------------------------------------------------------------
        public void RegisterAssembly(Assembly assembly) => RegisterAssembly(assembly, true);

        private void RegisterAssembly(Assembly assembly, bool log)
        {
            if (assembly.IsDynamic || !_assemblies.Add(assembly) || !UsesToolApi(assembly))
                return;
            int tools = _tools.Count;
            int controls = _controls.Count;

            foreach (ToolCategoryAttribute category in assembly.GetCustomAttributes<ToolCategoryAttribute>())
                _categories[category.Name] = category;
            foreach (ToolGroupAttribute group in assembly.GetCustomAttributes<ToolGroupAttribute>())
                _groups[(group.Category, group.Name)] = group;

            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                types = e.Types.Where(t => t is not null).ToArray()!;
            }
            int panelTypes = _panelTypes.Count;
            int inspectorTools = _inspectorTools.Count;
            int menuTools = _menuTools.Count;
            int settingsPages = _settingsPages.Count;
            foreach (Type type in types.OrderBy(t => t.MetadataToken))
            {
                ToolEntry? tool = RegisterTool(type);
                RegisterControls(type, tool);
                RegisterContextMenuButton(type, tool);
                RegisterPanelType(type);
                RegisterInspectorTool(type);
                RegisterContextMenuTool(type);
                RegisterSettingsPage(type);
            }
            if (_settingsPages.Count != settingsPages)
                SortSettingsPages();

            if (_tools.Count != tools || _controls.Count != controls || _panelTypes.Count != panelTypes || _inspectorTools.Count != inspectorTools
                || _menuTools.Count != menuTools || _settingsPages.Count != settingsPages)
            {
                Version++;
                if (log)
                {
                    Debug.Log($"[Tools] {assembly.GetName().Name}: registered {_tools.Count - tools} tool(s), {_controls.Count - controls} control(s)");
                    ActivateDefault();
                    SyncSelection();
                }
                Refresh();
            }
        }

        // Removes everything assembly registered (a project's editor scripts before a reload): its tools, controls,
        // panel tools (closing their panels) and inspector tools.
        public void UnregisterAssembly(Assembly assembly)
        {
            if (!_assemblies.Remove(assembly))
                return;
            bool Owned(Type? type) => type is not null && type.Assembly == assembly;

            if (_active is not null && Owned(_active.Tool.GetType()))
                SetActive(null);
            foreach (ToolEntry entry in _tools.Where(e => Owned(e.Tool.GetType())).ToArray())
            {
                if (entry.Tool is IDisposable disposable)
                    Safe(entry.Attribute.Name, disposable.Dispose);
                _tools.Remove(entry);
            }
            _controls.RemoveAll(c => Owned(c.Method.DeclaringType));
            _guiControls.RemoveAll(c => Owned(c.Method.DeclaringType));
            _contextMenuEntries.RemoveAll(c => Owned(c.Method.DeclaringType));
            _panelTypes.RemoveAll(e => Owned(e.Type));
            foreach (var inspectorTool in _inspectorTools.Where(t => Owned(t.Tool.GetType())).ToArray())
            {
                if (inspectorTool.Tool is IDisposable disposable)
                    Safe(inspectorTool.Attribute.Name, disposable.Dispose);
                _inspectorTools.Remove(inspectorTool);
            }
            InspectorTools = _inspectorTools.OrderBy(t => t.Attribute.Priority).ThenBy(t => t.Order).Select(t => t.Tool).ToArray();
            foreach (var menuTool in _menuTools.Where(t => Owned(t.Tool.GetType())).ToArray())
            {
                if (menuTool.Tool is IDisposable disposable)
                    Safe(menuTool.Tool.GetType().Name, disposable.Dispose);
                _menuTools.Remove(menuTool);
            }
            foreach (SettingsPageEntry page in _settingsPages.Where(p => Owned(p.Page.GetType())).ToArray())
            {
                if (page.Page is IDisposable disposable)
                    Safe(page.Name, disposable.Dispose);
                _settingsPages.Remove(page);
            }
            SortSettingsPages();
            foreach (IPanelTool panel in _panels.Where(p => Owned(p.GetType())).ToArray())
            {
                _panels.Remove(panel);
                _seenOpen.Remove(panel);
            }
            Version++;
            ActivateDefault();
            Refresh();
        }

        // Delivers a selection made before these tools were registered.
        private void SyncSelection()
        {
            if (Selection.Count > 0 && !ReferenceEquals(_selection, Selection.Objects))
                NotifySelection(Selection.Current);
        }

        private static bool UsesToolApi(Assembly assembly)
        {
            Assembly api = typeof(Tools).Assembly;
            if (assembly == api)
                return true;
            string? name = api.GetName().Name;
            return assembly.GetReferencedAssemblies().Any(r => r.Name == name);
        }

        private ToolEntry? RegisterTool(Type type)
        {
            EditorToolAttribute? attribute = type.GetCustomAttribute<EditorToolAttribute>();
            if (attribute is null)
                return null;
            if (type.IsAbstract || !typeof(ITool).IsAssignableFrom(type) || type.GetConstructor(Type.EmptyTypes) is null)
            {
                Debug.LogError($"[Tools] {type.FullName}: [EditorTool] needs a non-abstract ITool class with a parameterless constructor");
                return null;
            }
            ITool tool;
            try
            {
                tool = (ITool)Activator.CreateInstance(type)!;
            }
            catch (Exception e)
            {
                Debug.LogError($"[Tools] {type.FullName}: constructor threw: {(e as TargetInvocationException)?.InnerException ?? e}");
                return null;
            }
            ToolEntry entry = new()
            {
                Tool = tool,
                Attribute = attribute,
                Order = _order++,
                GuiAttribute = type.GetCustomAttribute<ToolGUIAttribute>(),
                NonCompact = type.GetCustomAttribute<NonCompactAttribute>(),
                Icon = ComponentIcons.Resolve(attribute.Icon, attribute.IconColor, imui.Icon.Gizmo),
            };
            entry.GuiIcon = entry.GuiAttribute?.Icon is string guiIcon
                ? ComponentIcons.Resolve(guiIcon, entry.GuiAttribute.IconColor, imui.Icon.Settings)
                : entry.Icon;
            entry.CompactIcon = CompactIconOf(entry.NonCompact);
            entry.Usability = SafeUsability(attribute.Name, () => tool.OnSelectItems(_selection));
            if (attribute.ActiveByDefault && tool is not IActivatableTool)
                Debug.LogWarning($"[Tools] {type.FullName}: ActiveByDefault is ignored on a passive tool (it doesn't implement IActivatableTool)");
            else if (attribute.ActiveByDefault && DefaultTool is ToolEntry existing)
                Debug.LogWarning($"[Tools] {type.FullName}: '{existing.Attribute.Name}' is already the default tool; only one ActiveByDefault tool is used");
            _tools.Add(entry);
            return entry;
        }

        private void RegisterInspectorTool(Type type)
        {
            InspectorToolAttribute? attribute = type.GetCustomAttribute<InspectorToolAttribute>();
            if (attribute is null)
                return;
            if (type.IsAbstract || !typeof(IInspectorTool).IsAssignableFrom(type) || type.GetConstructor(Type.EmptyTypes) is null)
            {
                Debug.LogError($"[Tools] {type.FullName}: [InspectorTool] needs a non-abstract IInspectorTool with a parameterless constructor");
                return;
            }
            IInspectorTool tool;
            try
            {
                tool = (IInspectorTool)Activator.CreateInstance(type)!;
            }
            catch (Exception e)
            {
                Debug.LogError($"[Tools] {type.FullName}: constructor threw: {(e as TargetInvocationException)?.InnerException ?? e}");
                return;
            }
            _inspectorTools.Add((tool, attribute, _order++));
            InspectorTools = _inspectorTools.OrderBy(t => t.Attribute.Priority).ThenBy(t => t.Order).Select(t => t.Tool).ToArray();
        }

        private void RegisterSettingsPage(Type type)
        {
            ProjectSettingsPageAttribute? attribute = type.GetCustomAttribute<ProjectSettingsPageAttribute>();
            if (attribute is null)
                return;
            if (type.IsAbstract || !typeof(ISettingsPage).IsAssignableFrom(type) || type.GetConstructor(Type.EmptyTypes) is null)
            {
                Debug.LogError($"[Tools] {type.FullName}: [ProjectSettingsPage] needs a non-abstract ISettingsPage with a parameterless constructor");
                return;
            }
            string id = editor.SettingsPages.IdOf(type, attribute);
            if (_settingsPages.Any(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)))
            {
                Debug.LogError($"[Tools] {type.FullName}: another settings page already has the id \"{id}\"");
                return;
            }
            try
            {
                _settingsPages.Add(new SettingsPageEntry((ISettingsPage)Activator.CreateInstance(type)!, attribute, id, _order++));
            }
            catch (Exception e)
            {
                Debug.LogError($"[Tools] {type.FullName}: constructor threw: {(e as TargetInvocationException)?.InnerException ?? e}");
            }
        }

        private void SortSettingsPages()
        {
            Dictionary<string, int> groupPriority = new(StringComparer.Ordinal);
            foreach (SettingsPageEntry page in _settingsPages)
                if (page.Group is string group)
                    groupPriority[group] = groupPriority.TryGetValue(group, out int priority) ? Math.Min(priority, page.Attribute.Priority) : page.Attribute.Priority;
            SettingsPages = _settingsPages
                .OrderBy(p => p.Group is null ? 0 : 1)
                .ThenBy(p => p.Group is null ? 0 : groupPriority[p.Group])
                .ThenBy(p => p.Group ?? string.Empty, StringComparer.Ordinal)
                .ThenBy(p => p.Attribute.Priority)
                .ThenBy(p => p.Order)
                .ToArray();
        }

        // A concrete IContextMenuTool that no other registration holds (not an [EditorTool], [InspectorTool] or panel).
        private void RegisterContextMenuTool(Type type)
        {
            if (type.IsAbstract || type.IsInterface || !typeof(IContextMenuTool).IsAssignableFrom(type) || typeof(Panel).IsAssignableFrom(type)
                || type.IsDefined(typeof(EditorToolAttribute), false) || type.IsDefined(typeof(InspectorToolAttribute), false))
                return;
            if (type.GetConstructor(Type.EmptyTypes) is null)
            {
                Debug.LogError($"[Tools] {type.FullName}: an IContextMenuTool needs a parameterless constructor");
                return;
            }
            try
            {
                _menuTools.Add(((IContextMenuTool)Activator.CreateInstance(type)!, _order++));
            }
            catch (Exception e)
            {
                Debug.LogError($"[Tools] {type.FullName}: constructor threw: {(e as TargetInvocationException)?.InnerException ?? e}");
            }
        }

        internal ToolUsability SafeMenuUsability(IContextMenuTool tool, ContextMenuContext context)
        {
            ToolUsability usability = SafeUsability(tool.GetType().Name, () => tool.OnContextMenu(context));
            return usability == ToolUsability.Usable && !tool.AllowLocked && ActorEditorState.AnyLockedInHierarchy(context.Targets)
                ? ToolUsability.Unusable : usability;
        }

        internal ContextMenuTarget? SafeMenuTarget(IContextMenuTool tool, ContextMenuContext context)
        {
            ContextMenuTarget? target = null;
            Safe(tool.GetType().Name, () => target = tool.OnContextMenuTarget(context));
            return target;
        }

        internal void SafeMenuGUI(IContextMenuTool tool, ContextMenu menu, ContextMenuContext context) =>
            Safe(tool.GetType().Name, () => tool.OnContextMenuGUI(menu, context));

        private void RegisterPanelType(Type type)
        {
            PanelToolAttribute? attribute = type.GetCustomAttribute<PanelToolAttribute>();
            if (attribute is null)
                return;
            if (type.IsAbstract || !typeof(Panel).IsAssignableFrom(type) || !typeof(IPanelTool).IsAssignableFrom(type)
                || type.GetConstructor(Type.EmptyTypes) is null)
            {
                Debug.LogError($"[Tools] {type.FullName}: [PanelTool] needs a non-abstract Panel that implements IPanelTool and has a parameterless constructor");
                return;
            }
            _panelTypes.Add(new PanelTypeEntry
            {
                Type = type,
                Attribute = attribute,
                Order = _order++,
                Icon = ComponentIcons.Resolve(attribute.Icon, attribute.IconColor, imui.Icon.Inspector),
            });
        }

        // ------------------------------------------------------------
        // Panel tools
        // ------------------------------------------------------------
        public T? OpenPanel<T>() where T : Panel, IPanelTool => OpenPanel(typeof(T)) as T;

        // The ribbon action of a panel tool. Unique: show the instance (creating it if needed) or hide it when it's
        // open. Non-unique: reopen the first instance when it's closed, otherwise open another instance. Returns the
        // panel that was shown, or null when it was hidden.
        public Panel? OpenPanel(Type type)
        {
            PanelTypeEntry? entry = _panelTypes.FirstOrDefault(e => e.Type == type);
            List<Panel> instances = Instances(type);
            Panel? first = instances.FirstOrDefault(p => ((IPanelTool)p).InstanceIndex == 0) ?? instances.FirstOrDefault();
            bool unique = entry?.Attribute.Unique ?? false;
            if (first is not null && (unique || !first.IsOpen))
            {
                if (unique && first.IsOpen)
                {
                    first.Close();
                    return null;
                }
                first.Open();
                first.Focus();
                return first;
            }
            int index = 0;
            while (instances.Any(p => ((IPanelTool)p).InstanceIndex == index))
                ++index;
            Panel? panel = null;
            Safe(type.Name, () =>
            {
                Panel created = (Panel)Activator.CreateInstance(type)!;
                ((IPanelTool)created).InstanceIndex = index;
                if (created.Register())
                {
                    created.Open();
                    panel = created;
                }
            });
            SyncPanels();
            return panel;
        }

        private static List<Panel> Instances(Type type) => ImUI.RegisteredPanels.Where(p => p.GetType() == type).ToList();

        private RibbonItem PanelItem(PanelTypeEntry entry)
        {
            PanelToolAttribute a = entry.Attribute;
            Type type = entry.Type;
            RibbonItem item = new()
            {
                Label = a.Name,
                Tooltip = a.Tooltip,
                Style = RibbonItemStyle.Wide,
                IsToggled = a.Unique ? () => Instances(type).Any(p => p.IsOpen) : null,
                Dot = a.Unique ? ToggleDot.Check : ToggleDot.None,
                Clicked = () => OpenPanel(type),
                Shortcut = ShortcutOf(type.FullName!),
            };
            ApplyIcon(item, entry.Icon, a.IconColor);
            return item;
        }

        private void RegisterControls(Type type, ToolEntry? tool)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
            foreach (MethodInfo method in type.GetMethods(flags).OrderBy(m => m.MetadataToken))
            {
                ToolButtonAttribute? button = method.GetCustomAttribute<ToolButtonAttribute>();
                ToolToggleAttribute? toggle = method.GetCustomAttribute<ToolToggleAttribute>();
                if (method.GetCustomAttribute<ToolGUIAttribute>() is { } placement)
                {
                    if (!method.IsStatic || method.ReturnType != typeof(void) || method.GetParameters().Length != 0 || placement.Category is null || placement.Group is null)
                        Debug.LogError($"[Tools] {type.FullName}.{method.Name}: [ToolGUI] on a method needs a static void M() with Category and Group");
                    else
                        _guiControls.Add((method, placement, _order++, ComponentIcons.Resolve(placement.Icon, placement.IconColor, imui.Icon.None)));
                    continue;
                }
                if (button is null && toggle is null)
                    continue;
                string where = $"{type.FullName}.{method.Name}";
                ToolLayoutAttribute layout = (ToolLayoutAttribute?)button ?? toggle!;
                string label = button?.Label ?? toggle!.Label;
                bool isToggle = button is null;

                bool signatureOk = isToggle
                    ? method.ReturnType == typeof(bool) && method.GetParameters() is [{ ParameterType: var p }] && p == typeof(bool)
                    : method.ReturnType == typeof(void) && method.GetParameters().Length == 0;
                if (!signatureOk)
                {
                    Debug.LogError($"[Tools] {where}: " + (isToggle ? "[ToolToggle] needs bool M(bool requested)" : "[ToolButton] needs void M()"));
                    continue;
                }
                object? target = null;
                if (!method.IsStatic)
                {
                    if (tool is null)
                    {
                        Debug.LogError($"[Tools] {where}: instance controls must be declared on an [EditorTool] class; make it static");
                        continue;
                    }
                    target = tool.Tool;
                }

                string? category = layout.Category ?? tool?.Attribute.Category;
                string? group = layout.Group ?? tool?.Attribute.Group;
                if (method.IsStatic && tool is null && (category is null || group is null))
                {
                    Debug.LogError($"[Tools] {where}: Category and Group are required on a control outside a tool class");
                    continue;
                }

                MethodInfo? validator = null;
                string? validate = button?.Validate ?? toggle?.Validate;
                if (validate is not null)
                {
                    validator = type.GetMethod(validate, flags);
                    if (validator is null || validator.GetCustomAttribute<ToolValidatorAttribute>() is null
                        || validator.ReturnType != typeof(ToolUsability) || validator.GetParameters().Length != 0
                        || (!validator.IsStatic && target is null))
                    {
                        Debug.LogError($"[Tools] {where}: Validate = \"{validate}\" must name a [ToolValidator] ToolUsability {validate}() on {type.Name}");
                        validator = null;
                    }
                }

                string key = $"{type.FullName}.{method.Name}";
                ControlEntry entry = new()
                {
                    Method = method,
                    Target = target,
                    Label = label,
                    Key = key,
                    IsToggle = isToggle,
                    Layout = layout,
                    Category = category ?? DefaultCategory,
                    Group = group ?? DefaultGroup,
                    Order = _order++,
                    Validator = validator,
                    NonCompact = method.GetCustomAttribute<NonCompactAttribute>(),
                    Icon = ComponentIcons.Resolve(layout.Icon, layout.IconColor, imui.Icon.None),
                };
                entry.CompactIcon = CompactIconOf(entry.NonCompact);
                if (isToggle && toggle!.State is string stateName)
                {
                    MethodInfo? getter = type.GetMethod(stateName, flags);
                    if (getter is null || getter.ReturnType != typeof(bool) || getter.GetParameters().Length != 0 || (!getter.IsStatic && target is null))
                        Debug.LogError($"[Tools] {where}: State = \"{stateName}\" must name a bool {stateName}() on {type.Name}");
                    else
                        entry.StateGetter = getter;
                }
                if (button?.Hint is string hintName)
                {
                    MethodInfo? getter = type.GetMethod(hintName, flags);
                    if (getter is null || getter.ReturnType != typeof(NameHint) || getter.GetParameters().Length != 0 || (!getter.IsStatic && target is null))
                        Debug.LogError($"[Tools] {where}: Hint = \"{hintName}\" must name a NameHint? {hintName}() on {type.Name}");
                    else
                        entry.HintGetter = getter;
                }
                if (isToggle)
                    entry.State = ToggleStore.TryGet(key, out bool stored) ? stored : toggle!.Default;
                _controls.Add(entry);
            }
        }

        private void RegisterContextMenuButton(Type type, ToolEntry? tool)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
            foreach (MethodInfo method in type.GetMethods(flags).OrderBy(m => m.MetadataToken))
            {
                ContextMenuButtonAttribute? cbutton = method.GetCustomAttribute<ContextMenuButtonAttribute>();
                bool hasSeparator = method.GetCustomAttribute<MenuSeparatorAttribute>() is not null;
                if (cbutton is null)
                    continue;
                var button = cbutton;
                string where = $"{type.FullName}.{method.Name}";
                ToolLayoutAttribute layout = button;
                string label = button.Label;

                bool signatureOk = method.ReturnType == typeof(void) && method.GetParameters().Length == 0;
                if (!signatureOk)
                {
                    Debug.LogError($"[Tools] {where}: [ContextMenuButton] needs void M()");
                    continue;
                }
                object? target = null;
                if (!method.IsStatic)
                {
                    if (tool is null)
                    {
                        Debug.LogError($"[Tools] {where}: instance controls must be declared on an [EditorTool] class; make it static");
                        continue;
                    }
                    target = tool.Tool;
                }

                string? category = layout.Category ?? tool?.Attribute.Category;
                string? group = layout.Group ?? tool?.Attribute.Group;
                if (method.IsStatic && tool is null && (category is null || group is null))
                {
                    Debug.LogError($"[Tools] {where}: Category and Group are required on a control outside a tool class");
                    continue;
                }

                MethodInfo? validator = null;
                string? validate = button.Validate;
                if (validate is not null)
                {
                    validator = type.GetMethod(validate, flags);
                    if (validator is null || validator.GetCustomAttribute<ToolValidatorAttribute>() is null
                        || validator.ReturnType != typeof(ToolUsability) || validator.GetParameters().Length != 0
                        || (!validator.IsStatic && target is null))
                    {
                        Debug.LogError($"[Tools] {where}: Validate = \"{validate}\" must name a [ToolValidator] ToolUsability {validate}() on {type.Name}");
                        validator = null;
                    }
                }

                string key = $"{type.FullName}.{method.Name}";
                ContextMenuEntry entry = new()
                {
                    Method = method,
                    Target = target,
                    Label = label,
                    Key = key,
                    IsToggle = false,
                    Tooltip = cbutton?.Tooltip ?? "",
                    Category = category ?? DefaultCategory,
                    Group = group ?? DefaultGroup,
                    Order = _order++,
                    Validator = validator,
                    Icon = ComponentIcons.Resolve(layout.Icon, layout.IconColor, imui.Icon.None),
                    HasSeparator = hasSeparator,
                    AllowLocked = layout.AllowLocked,
                    Sources = button.Sources?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                };
                _contextMenuEntries.Add(entry);
            }
        }

        // The activatable ActiveByDefault tool with the lowest priority (then registration order).
        private ToolEntry? DefaultTool =>
            _tools.Where(e => e.Attribute.ActiveByDefault && e.Tool is IActivatableTool)
                .OrderBy(e => e.Attribute.Priority).ThenBy(e => e.Order).FirstOrDefault();

        private void ActivateDefault()
        {
            if (_active is null && DefaultTool is ToolEntry fallback && IsUsable(fallback))
                SetActive(fallback);
        }

        // ------------------------------------------------------------
        // Activation: one active tool at a time
        // ------------------------------------------------------------
        public bool IsActive(ITool tool) => _active is not null && ReferenceEquals(_active.Tool, tool);

        // Makes the tool the active one (replacing the current one) if it is usable; activating the active tool again
        // keeps it active.
        public void Activate(ITool tool)
        {
            if (Find(tool) is ToolEntry entry && entry != _active && IsUsable(entry))
                SetActive(entry);
        }

        // Deactivates the active tool; the default tool takes over when it's usable.
        public void Deactivate()
        {
            ToolEntry? leaving = _active;
            if (leaving is null)
                return;
            SetActive(null);
            FallBack(leaving);
        }

        private ToolEntry? Find(ITool tool) => _tools.FirstOrDefault(e => ReferenceEquals(e.Tool, tool));

        private static bool IsUsable(ToolEntry entry) => entry.Tool is IActivatableTool && entry.Usability == ToolUsability.Usable;

        private void FallBack(ToolEntry leaving)
        {
            if (DefaultTool is ToolEntry fallback && fallback != leaving && IsUsable(fallback))
                SetActive(fallback);
        }

        private void SetActive(ToolEntry? entry)
        {
            ToolEntry? previous = _active;
            if (previous == entry)
                return;
            if (previous is not null)
            {
                _active = null;
                previous.Active = false;
                if (previous.Tool is EditorTool previousTool)
                    previousTool.IsActive = false;
                if (previous.Tool is IActivatableTool leaving)
                    Safe(previous.Attribute.Name, leaving.OnDeactivate);
            }
            if (entry is null)
                return;
            _active = entry;
            entry.Active = true;
            if (entry.Tool is EditorTool editorTool)
                editorTool.IsActive = true;
            ToolContext context = new(this, entry.Tool);
            if (entry.Tool is IActivatableTool activatable)
                Safe(entry.Attribute.Name, () => activatable.OnActivate(context));
        }

        // ------------------------------------------------------------
        // Selection and validation
        // ------------------------------------------------------------
        // Called by Selection on every change: re-asks every tool, panel-tool instance and validator (the active tool hands
        // over to the default tool when it can no longer work), then delivers an asset selection to the active tool.
        public void NotifySelection(ToolSelection selection)
        {
            _selection = selection.Objects;
            Refresh();
            Debug.Log($"[Tools] selection: {selection.Count} item(s)");

            AssetRef[] assets = selection.Items<AssetRef>().ToArray();
            ToolEntry? active = _active;
            if (assets.Length == 0 || active is null)
                return;
            if (active.Tool is ISelectAssetItem single && assets.Length == 1)
                Safe(active.Attribute.Name, () => single.OnSelectAssetItem(assets[0]));
            if (active.Tool is ISelectAssetItems many)
                Safe(active.Attribute.Name, () => many.OnSelectAssetItems(assets));
        }

        // Re-runs OnSelectItems and every validator now (e.g. after state the validators read has changed).
        public void Invalidate() => Refresh();

        private void Refresh()
        {
            bool locked = ActorEditorState.AnyLockedInHierarchy(_selection);
            foreach (ToolEntry entry in _tools)
            {
                ITool tool = entry.Tool;
                entry.Usability = Gate(SafeUsability(entry.Attribute.Name, () => tool.OnSelectItems(_selection)), locked, entry.Attribute.AllowLocked);
            }
            if (_active is ToolEntry current && !IsUsable(current))
            {
                SetActive(null);
                FallBack(current);
            }
            ActivateDefault();
            foreach (IPanelTool panel in _panels.ToArray())
                Safe(panel.GetType().Name, () => panel.OnSelectItems(_selection));
            foreach (ControlEntry control in _controls)
            {
                MethodInfo? validator = control.Validator;
                control.Usability = Gate(validator is null
                    ? ToolUsability.Usable
                    : SafeUsability(control.Key, () => (ToolUsability)validator.Invoke(validator.IsStatic ? null : control.Target, null)!), locked, control.Layout.AllowLocked);
                if (control.StateGetter is MethodInfo getter)
                    Safe(control.Key, () => control.State = (bool)getter.Invoke(getter.IsStatic ? null : control.Target, null)!);
                if (control.HintGetter is MethodInfo hint)
                    Safe(control.Key, () => control.Hint = (NameHint?)hint.Invoke(hint.IsStatic ? null : control.Target, null));
            }
        }

        private static ToolUsability Gate(ToolUsability usability, bool locked, bool allowLocked) =>
            locked && !allowLocked && usability == ToolUsability.Usable ? ToolUsability.Unusable : usability;

        private void Invoke(ControlEntry control, Action<Exception>? failed = null)
        {
            using (Undo.Group(control.Label))
            {
                if (control.IsToggle)
                {
                    bool requested = !control.State;
                    bool accepted = failed is null ? requested : control.State;
                    Run(() => accepted = (bool)control.Method.Invoke(control.Target, [requested])!);
                    control.State = accepted;
                    ToggleStore.Set(control.Key, accepted);
                }
                else
                {
                    Run(() => control.Method.Invoke(control.Target, null));
                }
            }
            Refresh();

            void Run(Action action)
            {
                if (failed is null)
                {
                    Safe(control.Key, action);
                    return;
                }
                try
                {
                    action();
                }
                catch (Exception e)
                {
                    failed(e);
                }
            }
        }

        // Everything that can be run without drawing anything: activatable tools (keyed by type name), buttons and toggles
        // (keyed by type and method name). Asks the tools and validators again first.
        public List<ToolCommand> Commands()
        {
            Refresh();
            List<ToolCommand> commands = new();
            foreach (ToolEntry tool in _tools)
                if (tool.Tool is IActivatableTool)
                    commands.Add(new ToolCommand(tool.Tool.GetType().FullName!, tool.Attribute.Name, ToolCommandKind.Tool, tool.Attribute.Category ?? DefaultCategory,
                        tool.Attribute.Group ?? DefaultGroup, tool.Attribute.Description ?? tool.Attribute.Tooltip ?? string.Empty, tool.Attribute.OpensUI, tool.Usability, tool.Active));
            foreach (ControlEntry control in _controls)
                commands.Add(new ToolCommand(control.Key, control.Label, control.IsToggle ? ToolCommandKind.Toggle : ToolCommandKind.Button, control.Category,
                    control.Group, control.Layout.Description ?? control.Layout.Tooltip ?? string.Empty, control.Layout.OpensUI, control.Usability, control.IsToggle ? control.State : null));
            return commands;
        }

        // Runs a command as a click in the ribbon would, but reports what goes wrong. on: the state for a toggle (null
        // flips it). Refuses commands that can't run for the selection.
        public bool TryRun(string key, bool? on, out string error)
        {
            Refresh();
            error = string.Empty;
            if (_tools.FirstOrDefault(t => t.Tool is IActivatableTool && t.Tool.GetType().FullName == key) is { } tool)
            {
                if (!IsUsable(tool))
                    error = "it can't be used with the current selection";
                else
                    Activate(tool.Tool);
                return error.Length == 0;
            }
            if (_controls.FirstOrDefault(c => c.Key == key) is not { } control)
            {
                error = "there is no such command";
                return false;
            }
            if (control.Usability != ToolUsability.Usable)
            {
                error = "it can't be used with the current selection";
                return false;
            }
            if (control.IsToggle && on == control.State)
                return true;
            Exception? thrown = null;
            Invoke(control, e => thrown = e);
            if (thrown is null)
                return true;
            Exception cause = (thrown as TargetInvocationException)?.InnerException ?? thrown;
            Debug.LogException(cause);
            error = cause.Message;
            return false;
        }

        public bool GetToggle(string key) => _controls.FirstOrDefault(c => c.IsToggle && c.Key == key)?.State ?? false;

        internal List<ShortcutCommand> CollectShortcutCommands(Action<string> report)
        {
            List<ShortcutCommand> commands = new();
            foreach (ToolEntry tool in _tools)
            {
                if (tool.Tool is not IActivatableTool)
                    continue;
                EditorToolAttribute a = tool.Attribute;
                string id = tool.Tool.GetType().FullName!;
                commands.Add(new ShortcutCommand
                {
                    Id = id,
                    Label = a.Name,
                    Category = a.Category ?? DefaultCategory,
                    Group = a.Group ?? DefaultGroup,
                    Kind = ShortcutCommandKind.Tool,
                    Context = ContextOf(a.ShortcutContext),
                    Default = DefaultShortcut(id, a.Shortcut, report),
                    Run = () => TryRun(id, null, out string error) ? null : error,
                });
            }
            foreach (ControlEntry control in _controls)
            {
                string id = control.Key;
                commands.Add(new ShortcutCommand
                {
                    Id = id,
                    Label = control.Label,
                    Category = control.Category,
                    Group = control.Group,
                    Kind = control.IsToggle ? ShortcutCommandKind.Toggle : ShortcutCommandKind.Button,
                    Context = ContextOf(control.Layout.ShortcutContext),
                    Default = DefaultShortcut(id, control.Layout.Shortcut, report),
                    InPlay = control.Layout.ShortcutInPlay,
                    Run = () => TryRun(id, null, out string error) ? null : error,
                });
            }
            foreach (PanelTypeEntry panel in _panelTypes)
            {
                Type type = panel.Type;
                string id = type.FullName!;
                commands.Add(new ShortcutCommand
                {
                    Id = id,
                    Label = panel.Attribute.Name,
                    Category = PanelTools.Category,
                    Group = PanelTools.Group,
                    Kind = ShortcutCommandKind.Panel,
                    Context = ContextOf(panel.Attribute.ShortcutContext),
                    Default = DefaultShortcut(id, panel.Attribute.Shortcut, report),
                    Run = () =>
                    {
                        OpenPanel(type);
                        return null;
                    },
                });
            }
            return commands;

            static string ContextOf(string? context) => string.IsNullOrWhiteSpace(context) ? ShortcutRules.GlobalContext : context;

            static Shortcut? DefaultShortcut(string id, string? text, Action<string> report)
            {
                if (string.IsNullOrWhiteSpace(text))
                    return null;
                if (Shortcut.TryParse(text, out Shortcut shortcut))
                    return shortcut;
                report($"[Shortcuts] {id}: Shortcut = \"{text}\" isn't a valid shortcut");
                return null;
            }
        }

        // ------------------------------------------------------------
        // Scene view events for the active tool
        // ------------------------------------------------------------
        public void DispatchPointer(PointerEventType type, PointerEventData data)
        {
            ToolEntry? entry = _active;
            if (entry is null || data.Used)
                return;
            ITool tool = entry.Tool;
            Safe(entry.Attribute.Name, () =>
            {
                switch (type)
                {
                    case PointerEventType.Down when tool is IPointerDown down: down.OnPointerDown(data); break;
                    case PointerEventType.Up when tool is IPointerUp up: up.OnPointerUp(data); break;
                    case PointerEventType.Click when tool is IPointerClick click: click.OnPointerClick(data); break;
                    case PointerEventType.Move when tool is IPointerMove move: move.OnPointerMove(data); break;
                    case PointerEventType.BeginDrag when tool is IBeginDrag begin: begin.OnBeginDrag(data); break;
                    case PointerEventType.Drag when tool is IDrag drag: drag.OnDrag(data); break;
                    case PointerEventType.EndDrag when tool is IEndDrag end: end.OnEndDrag(data); break;
                    case PointerEventType.Scroll when tool is IScroll scroll: scroll.OnScroll(data); break;
                }
            });
        }

        public void DrawScene(SceneViewContext view)
        {
            if (_active?.Tool is IEditorSceneDraw draw)
                Safe(_active.Attribute.Name, () => draw.OnSceneGUI(view));
        }

        // ------------------------------------------------------------
        // Ribbon
        // ------------------------------------------------------------
        // Rebuilds the ribbon's categories from the registered tools, controls and tool GUIs. Item state is read each
        // frame from the cached usability, so only call this when Version changes.
        public void BuildRibbon(Ribbon ribbon)
        {
            ribbon.Clear();
            List<Entry> entries = new();
            foreach (ToolEntry tool in _tools)
            {
                if (tool.Tool is not IActivatableTool)
                    continue;
                EditorToolAttribute a = tool.Attribute;
                string category = a.Category ?? DefaultCategory;
                string group = a.Group ?? DefaultGroup;
                entries.Add(new Entry(category, group, a.Priority, tool.Order, ToolItem(tool)));
                if (tool.Tool is IEditorGUIDraw gui)
                {
                    ToolGUIAttribute? placement = tool.GuiAttribute;
                    int priority = placement is null || placement.Priority == int.MinValue ? a.Priority + 1000 : placement.Priority;
                    entries.Add(new Entry(placement?.Category ?? category, placement?.Group ?? group, priority, tool.Order, GuiItem(tool, gui)));
                }
            }
            foreach (ControlEntry control in _controls)
                entries.Add(new Entry(control.Category, control.Group, control.Layout.Priority, control.Order, ControlItem(control)));
            foreach (var gui in _guiControls)
            {
                string label = gui.Placement.Label ?? gui.Method.Name;
                RibbonItem item = new() { Label = label, OnGUI = () => Safe(label, () => gui.Method.Invoke(null, null)), NonCompact = true };
                ApplyIcon(item, gui.Icon, gui.Placement.IconColor);
                entries.Add(new Entry(gui.Placement.Category!, gui.Placement.Group!, gui.Placement.Priority == int.MinValue ? 0 : gui.Placement.Priority, gui.Order, item));
            }
            foreach (PanelTypeEntry panel in _panelTypes)
                entries.Add(new Entry(PanelTools.Category, PanelTools.Group, panel.Attribute.Priority, panel.Order, PanelItem(panel)));

            List<string> categoryOrder = entries.Select(e => e.Category).Distinct().ToList();
            List<string> categoryFirstUse = categoryOrder.ToList();
            categoryOrder.Sort((x, y) =>
            {
                int byPriority = CategoryPriority(x).CompareTo(CategoryPriority(y));
                if (byPriority != 0)
                    return byPriority;
                int byDeclared = _categories.ContainsKey(y).CompareTo(_categories.ContainsKey(x));
                return byDeclared != 0 ? byDeclared : categoryFirstUse.IndexOf(x).CompareTo(categoryFirstUse.IndexOf(y));
            });
            foreach (string categoryName in categoryOrder.ToArray())
            {
                _categories.TryGetValue(categoryName, out ToolCategoryAttribute? declared);
                ComponentIcon icon = ComponentIcons.Resolve(declared?.Icon, declared?.IconColor, imui.Icon.Gizmo);
                RibbonCategory category = new()
                {
                    Name = categoryName,
                    Tooltip = declared?.Tooltip,
                    Icon = icon.Icon == imui.Icon.None ? imui.Icon.Gizmo : icon.Icon,
                    IconColor = declared?.IconColor is null ? null : icon.Color,
                };
                List<Entry> inCategory = entries.Where(e => e.Category == categoryName).ToList();
                List<string> groupOrder = inCategory.Select(e => e.Group).Distinct().ToList();
                List<string> firstUse = groupOrder.ToList();
                groupOrder.Sort((x, y) =>
                {
                    int byPriority = GroupPriority(categoryName, x).CompareTo(GroupPriority(categoryName, y));
                    if (byPriority != 0)
                        return byPriority;
                    int byDeclared = _groups.ContainsKey((categoryName, y)).CompareTo(_groups.ContainsKey((categoryName, x)));
                    return byDeclared != 0 ? byDeclared : firstUse.IndexOf(x).CompareTo(firstUse.IndexOf(y));
                });
                foreach (string groupName in groupOrder)
                {
                    _groups.TryGetValue((categoryName, groupName), out ToolGroupAttribute? g);
                    RibbonGroup group = new()
                    {
                        Name = groupName,
                        Tooltip = g?.Tooltip,
                        Collapsed = g?.Collapsed ?? false,
                        IconColumns = g?.IconColumns ?? 4,
                        Width = g?.Width ?? 150.0f,
                    };
                    foreach (Entry entry in inCategory.Where(e => e.Group == groupName).OrderBy(e => e.Priority).ThenBy(e => e.Order))
                        group.Items.Add(entry.Item);
                    category.Groups.Add(group);
                }
                ribbon.Categories.Add(category);
            }
        }

        private int CategoryPriority(string name) => _categories.TryGetValue(name, out ToolCategoryAttribute? c) ? c.Priority : 0;

        private int GroupPriority(string category, string name) =>
            _groups.TryGetValue((category, name), out ToolGroupAttribute? g) ? g.Priority : 0;

        private RibbonItem ToolItem(ToolEntry tool)
        {
            EditorToolAttribute a = tool.Attribute;
            RibbonItem item = new()
            {
                Label = a.Name,
                Tooltip = a.Tooltip is null ? null : $"{a.Name}\n{a.Tooltip}",
                Style = a.Style == ToolItemStyle.Wide ? RibbonItemStyle.Wide : RibbonItemStyle.Icon,
                IsEnabled = () => tool.Usability == ToolUsability.Usable,
                IsVisible = () => tool.Usability != ToolUsability.NotApplicable,
                IsToggled = () => tool.Active,
                Clicked = () => Activate(tool.Tool),
                NonCompact = tool.NonCompact is not null,
                Shortcut = ShortcutOf(tool.Tool.GetType().FullName!),
            };
            ApplyIcon(item, tool.Icon, a.IconColor);
            ApplyCompactIcon(item, tool.CompactIcon, tool.NonCompact?.IconColor);
            return item;
        }

        private RibbonItem ControlItem(ControlEntry control)
        {
            ToolLayoutAttribute a = control.Layout;
            RibbonItem item = new()
            {
                Label = control.Label,
                Tooltip = a.Tooltip,
                Style = a.Style == ToolItemStyle.Icon ? RibbonItemStyle.Icon : RibbonItemStyle.Wide,
                IsEnabled = () => control.Usability == ToolUsability.Usable,
                IsVisible = () => control.Usability != ToolUsability.NotApplicable,
                IsToggled = control.IsToggle ? () => control.State : null,
                Dot = control.IsToggle ? ToggleDot.Check : ToggleDot.None,
                Clicked = () => Invoke(control),
                NonCompact = control.NonCompact is not null,
                Shortcut = ShortcutOf(control.Key),
                Hint = control.HintGetter is null ? null : () => control.Hint,
            };
            ApplyIcon(item, control.Icon, a.IconColor);
            ApplyCompactIcon(item, control.CompactIcon, control.NonCompact?.IconColor);
            return item;
        }

        private Func<string?> ShortcutOf(string id) => () => Shortcuts.TextOf(id);

        private RibbonItem GuiItem(ToolEntry tool, IEditorGUIDraw gui)
        {
            RibbonItem item = new()
            {
                Label = tool.Attribute.Name,
                IsVisible = () => tool.Active,
                OnGUI = () => Safe(tool.Attribute.Name, gui.OnGUI),
                NonCompact = true,
            };
            ApplyIcon(item, tool.GuiIcon, tool.GuiAttribute?.Icon is null ? tool.Attribute.IconColor : tool.GuiAttribute.IconColor);
            return item;
        }

        private static void ApplyIcon(RibbonItem item, ComponentIcon icon, string? colorHex)
        {
            if (icon.Texture != null && icon.Texture.IsValid)
            {
                Texture texture = icon.Texture;
                item.DrawIcon = (draw, rect, _) => draw.Image(texture, rect);
                return;
            }
            item.Icon = icon.Icon;
            item.IconColor = colorHex is null ? null : icon.Color;
        }

        private static ComponentIcon? CompactIconOf(NonCompactAttribute? attribute) =>
            attribute?.Icon is string name ? ComponentIcons.Resolve(name, attribute.IconColor, imui.Icon.Settings) : null;

        private static void ApplyCompactIcon(RibbonItem item, ComponentIcon? icon, string? colorHex)
        {
            if (icon is not ComponentIcon resolved)
                return;
            if (resolved.Texture != null && resolved.Texture.IsValid)
            {
                Texture texture = resolved.Texture;
                item.DrawCompactIcon = (draw, rect, _) => draw.Image(texture, rect);
                return;
            }
            item.CompactIcon = resolved.Icon;
            item.CompactIconColor = colorHex is null ? null : resolved.Color;
        }

        // ------------------------------------------------------------
        // Error handling: tool code never breaks the editor; each failure is reported once per tool or control.
        // ------------------------------------------------------------
        private void Safe(string owner, Action action)
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                Report(owner, e);
            }
        }

        private ToolUsability SafeUsability(string owner, Func<ToolUsability> query)
        {
            try
            {
                return query();
            }
            catch (Exception e)
            {
                Report(owner, e);
                return ToolUsability.Unusable;
            }
        }

        private void Report(string owner, Exception e)
        {
            Exception inner = (e as TargetInvocationException)?.InnerException ?? e;
            if (_reported.Add(owner + "|" + inner.GetType().FullName))
                Debug.LogError($"[Tools] {owner} threw (reported once): {inner}");
        }
    }
}
