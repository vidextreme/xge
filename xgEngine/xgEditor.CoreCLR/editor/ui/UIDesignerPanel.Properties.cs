// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;
using xg.ui;

namespace xgEditor.CoreCLR
{
    // The right panel: what is selected, card by card, with its tabs on its left edge.
    public sealed partial class UIDesignerPanel
    {
        private const string Amber = "Differs from its style";

        private readonly UIFields _fields = new();
        private readonly TagField _tags = new("##ui_tags", TagFieldMode.Asset);
        private int _rightTab;
        private List<UIIssue> _issues = new();
        private int _issuesVersion = -1;

        private List<UIIssue> Issues
        {
            get
            {
                int version = HashCode.Combine(Driver!.Version, Theme.Version, UIScripts.Generation);
                if (_issuesVersion != version)
                    (_issues, _issuesVersion) = (Driver.Issues(), version);
                return _issues;
            }
        }

        private bool InCanvas(UIElementData element) => Document.ParentOf(element)?.Type == UIElementType.Canvas;

        private static bool HasCard(UIElementData element, UIPropertyCard card) =>
            UICatalog.Properties.Any(p => p.Card == card && p.IsFor(element.Type) && !p.Has(UIPropertyFlags.Internal));

        private void DrawRight(float height)
        {
            UIElementData? active = Driver is { Error: null } ? Active : null;
            bool root = active is not null && ReferenceEquals(active, Document.Root);
            bool content = active is not null && (HasCard(active, UIPropertyCard.Text) || HasCard(active, UIPropertyCard.Image) || HasCard(active, UIPropertyCard.Value) || active.Type is UIElementType.Document or UIElementType.List);
            SideTab[] tabs =
            {
                SideTab.All("Everything of the selected element"),
                new SideTab("Document: theme, scaling and how it behaves on the screen", Icon.UIDocument, AssetIndex.UIDocumentColor) { DividerBefore = true, Enabled = root },
                new SideTab("Layout: placement and how the children lie", Icon.UICanvas, UILook.BasicColor) { Enabled = active is not null },
                new SideTab("Content: text, image and value", Icon.UIText, new Color32(110, 190, 120, 255)) { Enabled = content },
                new SideTab("Style: colors and shape, per state", Icon.UITheme, AssetIndex.UIThemeColor) { Enabled = active is not null },
                new SideTab("Effects: gradient, shadow, blur and mask", Icon.Effects, new Color32(230, 130, 180, 255)) { Enabled = active is not null },
                new SideTab("Interaction: events and navigation", Icon.Cursor, new Color32(92, 200, 190, 255)) { Enabled = active is not null },
                new SideTab("Motion: moved, scaled and turned after the layout", Icon.Wave, new Color32(170, 140, 230, 255)) { Enabled = active is not null },
            };
            _rightTab = Math.Clamp(_rightTab, 0, tabs.Length - 1);
            int shown = tabs[_rightTab].Enabled ? _rightTab : 0, picked = shown;
            SideTabs.Draw("##ui_right_tabs", height, TabEdge.Left, tabs, ref picked);
            if (picked != shown)
                _rightTab = shown = picked;
            using ScrollAreaScope area = Gui.ScrollArea("##ui_right", new Vector2(0.0f, height), ScrollAreaFlags.Padded);
            if (!area.IsOpen)
                return;
            ChoreoGraphView.FillBackground();
            if (active is null)
                return;
            DrawHeader(active);
            bool On(int tab) => shown == 0 || shown == tab;
            if (On(1) && root)
                DrawDocument();
            if (On(2))
            {
                DrawPlacement(active);
                if (HasCard(active, UIPropertyCard.Layout))
                    Rows(active, UIPropertyCard.Layout, "Layout", Icon.UIColumn);
            }
            if (On(3))
                DrawContent(active);
            if (On(4))
                DrawStyle(active);
            if (On(5))
                Rows(active, UIPropertyCard.Effects, "Effects", Icon.Effects);
            if (On(6))
            {
                DrawEvents(active);
                Rows(active, UIPropertyCard.Navigation, "Navigation", Icon.Move);
            }
            if (On(7))
                Rows(active, UIPropertyCard.Motion, "Motion", Icon.Wave);
            if (On(1) && root)
                DrawIssuesAndTags();
        }

        private static CardScope RightCard(string title, Icon icon) => Gui.Card("##ui_card_" + title, title, icon, null, Style.Color(StyleColor.Icon));

        private void DrawHeader(UIElementData active)
        {
            if (_selected.Count > 1)
            {
                using (Gui.Card("##ui_header", $"{_selected.Count} Elements", Icon.Stack, null, Style.Color(StyleColor.Icon)))
                    ChoreoFields.Wrapped("##ui_many", $"Shows {active.Title}. A change goes to all of them that have the value.", Style.Color(StyleColor.TextDim));
                return;
            }
            using (Gui.Card("##ui_header", UILook.NameOf(active.Type), UILook.IconOf(active.Type), null, UILook.ColorOf(active.Type)))
            {
                if (ChoreoFields.Text("ui.name." + active.Id, "Name", active.Name, out string name))
                    Do($"Rename {active.Title}", () => UIEdit.Rename(Document, active, name));
                Gui.Tooltip("Scripts find an element by its name");
                if (UILook.Containers.Contains(active.Type))
                {
                    int at = Array.IndexOf(UILook.Containers, active.Type);
                    if (ChoreoFields.Combo("Type", at, UILook.Containers.Select(UILook.NameOf).ToArray(), out int picked))
                        Do($"Change {active.Title} to {UILook.Containers[picked]}", () => UIEdit.SetType(Document, active, UILook.Containers[picked]));
                    Gui.Tooltip("Another container keeps the children");
                }
                foreach (UIPropertyDef def in Defs(active, UIPropertyCard.Element))
                    Row(active, def);
                foreach (UIIssue issue in Issues.Where(i => i.Where.Length > 0 && (i.Where == active.Title || i.Where.Contains($"\"{active.Title}\"") || i.Where.StartsWith(active.Title + " ", StringComparison.Ordinal))).Take(4))
                    ChoreoFields.Wrapped("##issue" + issue.Message, "! " + issue.Message, issue.Error ? ChoreoGraphView.IssueColor : Style.Color(StyleColor.IconWarning));
            }
        }

        // ------------------------------------------------------------
        // Rows
        // ------------------------------------------------------------

        private IEnumerable<UIPropertyDef> Defs(UIElementData element, UIPropertyCard card) =>
            UICatalog.Properties.Where(p => p.Card == card && p.IsFor(element.Type) && !p.Has(UIPropertyFlags.Internal) && Applies(element, p));

        private float Number(UIElementData element, UIProperty property) => Read(element, UICatalog.Get(property), "Normal", out _, out _).X;

        private bool Applies(UIElementData element, UIPropertyDef def)
        {
            bool root = ReferenceEquals(element, Document.Root), free = InCanvas(element);
            if (root && def.Card == UIPropertyCard.Placement)
                return false;
            if (def.Has(UIPropertyFlags.InCanvas) && !free || def.Has(UIPropertyFlags.InFlow) && free)
                return false;
            bool stretchX = free && Number(element, UIProperty.AnchorX) == (float)UIAnchor.Stretch, stretchY = free && Number(element, UIProperty.AnchorY) == (float)UIAnchor.Stretch;
            float width = Number(element, UIProperty.WidthMode), high = Number(element, UIProperty.HeightMode);
            return def.Id switch
            {
                UIProperty.EndX => stretchX,
                UIProperty.EndY => stretchY,
                UIProperty.WidthMode => !stretchX,
                UIProperty.HeightMode => !stretchY,
                UIProperty.Width => !stretchX && width == (float)UISize.Fixed,
                UIProperty.Height => !stretchY && high == (float)UISize.Fixed,
                UIProperty.FillEnd => Number(element, UIProperty.Gradient) != 0.0f,
                UIProperty.GradientAngle => Number(element, UIProperty.Gradient) == (float)UIGradient.Linear,
                UIProperty.TextOutlineWidth => Read(element, UICatalog.Get(UIProperty.TextOutline), "Normal", out _, out _).W > 0.0f,
                UIProperty.SoftEdge => element.Type is UIElementType.Scroll or UIElementType.List || Number(element, UIProperty.Clip) != 0.0f,
                UIProperty.Grow => width == (float)UISize.Fill || high == (float)UISize.Fill,
                _ => true,
            };
        }

        // What a property shows as in a state, and where that comes from: the saved node and whether the element itself has it.
        private UIValue Read(UIElementData element, UIPropertyDef def, string state, out JsonNode? node, out bool own)
        {
            node = (state == "Normal" ? element.Values : element.States.GetValueOrDefault(state))?[def.Name];
            own = node is not null;
            node ??= Theme.SourceOf(element.Style, state, def.Name)?.Value;
            if (node is null && state != "Normal")
                return Read(element, def, "Normal", out node, out _);
            if (node is not null && Theme.TryRead(def, node, out UIValue value, out _))
                return value;
            UIValue standard = UICatalog.DefaultOf(element.Type, def.Id);
            node ??= def.Kind is UIValueKind.Element || def.IsText ? null : UICatalog.Write(def, standard);
            return standard;
        }

        private void Rows(UIElementData element, UIPropertyCard card, string title, Icon icon)
        {
            List<UIPropertyDef> defs = Defs(element, card).ToList();
            if (defs.Count == 0)
                return;
            using (RightCard(title, icon))
                foreach (UIPropertyDef def in defs)
                    Row(element, def);
        }

        private static string LabelOf(UIPropertyDef def) => def.Id switch
        {
            UIProperty.Width or UIProperty.Height => string.Empty,
            _ => def.Label,
        };

        private void Row(UIElementData element, UIPropertyDef def)
        {
            bool styled = def.Has(UIPropertyFlags.Styled), bindable = def.Kind != UIValueKind.Element;
            string state = styled ? _state : "Normal";
            UIValue value = Read(element, def, state, out JsonNode? node, out bool own);
            UIBindingData? bound = state == "Normal" ? element.Bindings.GetValueOrDefault(def.Name) : null;
            string label = LabelOf(def);
            ChoreoRowMarks marks = new()
            {
                Own = own && styled && element.Style.Length > 0 && bound is null,
                Linkable = bindable && bound is null && state == "Normal",
                LinkTooltip = "Bind it to a value of an actor",
                Tooltip = Amber,
                Revert = () => SetValue(def, null),
                Menu = () => ValueMenu(element, def, node, own, bound),
            };
            UIFields.Marked(marks, () =>
            {
                if (bound is not null)
                    DrawBound(element, def, label, bound);
                else if (def.Kind == UIValueKind.Element)
                {
                    UIElementData? to = node is JsonValue id && id.TryGetValue(out string? key) ? Document.Find(key) : null;
                    if (UIFields.Pick(def.Name, label, to?.Title ?? "None", to is null ? Icon.None : UILook.IconOf(to.Type), to is null ? default : UILook.ColorOf(to.Type), def.Tooltip))
                        ElementTargets(def);
                }
                else if (UICatalog.TokenOf(def, node) is { } token)
                {
                    if (UIFields.Token(def, label, token, Theme))
                        TokenMenu(def, value);
                }
                else if (_fields.Value($"ui.{element.Id}.{state}/{def.Name}", def, label, node, out JsonNode? edited))
                    Write(element, def, edited, node);
            });
        }

        private void Write(UIElementData element, UIPropertyDef def, JsonNode? edited, JsonNode? before)
        {
            if (def.Id is UIProperty.AnchorX or UIProperty.AnchorY && UICatalog.TryRead(def, edited, out UIValue anchor, out _))
            {
                bool vertical = def.Id == UIProperty.AnchorY;
                Each($"Set {def.Label}", InCanvas, e =>
                {
                    if (BoxOf(e) is not { } box || Document.ParentOf(e) is not { } parent || BoxOf(parent) is not { } room)
                        return UIEdit.Set(Document, e, "Normal", def.Name, edited);
                    float at = vertical ? box.min.y - room.min.y : Document.RightToLeft ? room.max.x - box.max.x : box.min.x - room.min.x;
                    UIEdit.SetAnchor(e, vertical, (UIAnchor)(int)anchor.X, at, vertical ? box.Height : box.Width, vertical ? room.Height : room.Width);
                    return null;
                });
                return;
            }
            SetValue(def, edited);
        }

        private void ElementTargets(UIPropertyDef def) => OpenMenu("ui.target", new ContextMenuTarget(Icon.Move, def.Label), menu =>
        {
            menu.Item("None", Icon.None, () => SetValue(def, null), tooltip: "The nearest one in that direction");
            menu.List("Elements", Document.Elements.Where(e => e != Active && (e.Type is UIElementType.Button or UIElementType.Slider or UIElementType.Toggle or UIElementType.Input || Number(e, UIProperty.Focusable) != 0.0f))
                .Select(e => new ContextMenu.ListItem(e.Title, UILook.IconOf(e.Type), () => SetValue(def, e.Id), IconColor: UILook.ColorOf(e.Type))).ToList(), 12);
        });

        private void TokenMenu(UIPropertyDef def, UIValue value) => OpenMenu("ui.token", new ContextMenuTarget(Icon.Tag, def.Label), menu =>
        {
            menu.Item("Custom", Icon.None, () => SetValue(def, UICatalog.Write(def, value)), tooltip: "A value of its own, which no longer follows the theme");
            menu.List("Tokens", UIFields.Tokens(def, Theme, node => SetValue(def, node)), 12);
        });

        private void ValueMenu(UIElementData element, UIPropertyDef def, JsonNode? node, bool own, UIBindingData? bound) => OpenMenu("ui.value", new ContextMenuTarget(Icon.Data, def.Label, element.Title), menu =>
        {
            bool text = def.Id is UIProperty.Text or UIProperty.Placeholder;
            menu.Item("Revert", Icon.Undo, () => SetValue(def, null), enabled: own, tooltip: def.Has(UIPropertyFlags.Styled) ? "Back to what its style says" : "Back to the default");
            if (bound is not null)
                menu.Item("Remove Binding", Icon.Trash, () => Each($"Unbind {def.Label}", e => e.Bindings.ContainsKey(def.Name), e => UIEdit.Bind(Document, e, def.Name, string.Empty)));
            if (UICatalog.TokenOf(def, node) is not null && Theme.TryRead(def, node, out UIValue value, out _))
                menu.Item("Custom", Icon.None, () => SetValue(def, UICatalog.Write(def, value)), tooltip: "A value of its own, which no longer follows the theme");
            menu.List("Use Token", UIFields.Tokens(def, Theme, set => SetValue(def, set)));
            if (def.Kind == UIValueKind.Element || _state != "Normal" && def.Has(UIPropertyFlags.Styled))
                return;
            if (text)
                menu.List("Insert a Value", Paths(false).Select(p => p with { Clicked = () => SetValue(def, (node?.ToString() ?? string.Empty) + "{" + p.Keywords + "}") }).Select(Item).ToList(), 10);
            menu.List("Bind To", Paths(false).Select(p => p with { Clicked = () => BindTo(def.Name, def.Label, p.Keywords, node) }).Select(Item).ToList(), 10);
        });

        // ------------------------------------------------------------
        // Bindings
        // ------------------------------------------------------------

        private sealed record PathChoice(string Text, string Keywords, string Hint, bool Item, Action Clicked);

        private static ContextMenu.ListItem Item(PathChoice choice) => new(choice.Text, choice.Item ? Icon.UIList : Icon.Actor, choice.Clicked, IconColor: UILook.Slot, Hint: choice.Hint);

        private readonly Dictionary<(string, bool), List<(string Path, string Type)>> _members = new();
        private int _membersOf = -1;

        private List<(string Path, string Type)> MembersOf(string type, bool methods)
        {
            if (_membersOf != UIScripts.Generation)
                _members.Clear();
            _membersOf = UIScripts.Generation;
            if (!_members.TryGetValue((type, methods), out List<(string, string)>? known))
                _members[(type, methods)] = known = UIScripts.Members(type, methods);
            return known;
        }

        // Every value (or method) the slots offer. A slot without a type offers what its previewed actor or the document's
        // other bindings name, else every component.
        private List<PathChoice> Paths(bool methods)
        {
            List<PathChoice> paths = new();
            foreach (UISlotData slot in Document.Slots)
            {
                if (slot.IsItem)
                {
                    if (slot.Type.Length > 0)
                        foreach ((string member, string kind) in MembersOf(slot.Type, methods))
                            paths.Add(new PathChoice($"{slot.Name} > {member}", $"{slot.Name} > {member}", kind, true, () => { }));
                    continue;
                }
                List<(string Path, string Type)> all = MembersOf(string.Empty, false);
                HashSet<string> wanted = AskedOf(slot).ToHashSet();
                if (slot.Type.Length > 0)
                    wanted.Add(ShortType(slot.Type));
                if (_previewed.TryGetValue(slot.Id, out ActorID actor) && actor.Value != 0)
                {
                    List<object> components = new();
                    ActorTree.GetComponents(actor, components);
                    foreach (object component in components)
                        wanted.Add(component.GetType().Name);
                }
                foreach ((string component, string key) in wanted.Count > 0 ? all.Where(c => wanted.Contains(c.Path)) : all)
                    foreach ((string member, string kind) in MembersOf(key, methods))
                        paths.Add(new PathChoice($"{slot.Name} > {component}.{member}", $"{slot.Name} > {component}.{member}", kind, false, () => { }));
            }
            return paths;
        }

        private void BindTo(string target, string label, string from, JsonNode? preview) => Each($"Bind {label}", _ => true, e => UIEdit.Bind(Document, e, target, from, null, UICatalog.Find(target) is { } def && UICatalog.TokenOf(def, preview) is null ? preview : null));

        private void DrawBound(UIElementData element, UIPropertyDef def, string label, UIBindingData bound)
        {
            string? wrong = UIPath.TryParse(bound.From, out UIPath? path) && Document.Slot(path.Slot) is { } slot ? UIScripts.CheckPath(slot, path, false) : "Its slot is missing";
            if (UIFields.Pick(def.Name, label, "~ " + bound.From, wrong is null ? Icon.Link : Icon.Warning, wrong is null ? UILook.Slot : Style.Color(StyleColor.IconWarning),
                    wrong is null ? $"{def.Tooltip}\nRead from {bound.From}. Click for another value" : wrong))
                OpenMenu("ui.bind", new ContextMenuTarget(Icon.Link, def.Label, element.Title), menu =>
                {
                    menu.Item("Remove Binding", Icon.Trash, () => Each($"Unbind {def.Label}", e => e.Bindings.ContainsKey(def.Name), e => UIEdit.Bind(Document, e, def.Name, string.Empty)));
                    menu.List("Bind To", Paths(false).Select(p => p with { Clicked = () => Do($"Bind {def.Label}", () => { bound.From = p.Keywords; }) }).Select(Item).ToList(), 12);
                });
            if (_fields.Value($"ui.{element.Id}.fallback/{def.Name}Fallback", def, "   Fallback", bound.Fallback, out JsonNode? fallback))
                Do($"Set Fallback of {def.Label}", () => { bound.Fallback = fallback; });
            Gui.Tooltip("Shown while its slot is empty");
            if (_fields.Value($"ui.{element.Id}.preview/{def.Name}Preview", def, "   Preview", bound.Preview, out JsonNode? preview))
                Do($"Set Preview of {def.Label}", () => { bound.Preview = preview; });
            Gui.Tooltip("Shown here only, while the slot isn't previewed with an actor");
            if (def.Id == UIProperty.Value && element.Type is UIElementType.Slider or UIElementType.Toggle || def.Id == UIProperty.Text && element.Type == UIElementType.Input)
            {
                bool both = bound.TwoWay;
                if (Gui.Checkbox("Write Back", ref both))
                    Do("Change Write Back", () => bound.TwoWay = both);
                Gui.Tooltip("What the player changes is written to the bound value too");
            }
        }

        // ------------------------------------------------------------
        // Cards
        // ------------------------------------------------------------

        private void DrawPlacement(UIElementData active)
        {
            if (Document.ParentOf(active) is not { } parent)
                return;
            using (RightCard("Placement", Icon.UICanvas))
            {
                foreach (UIPropertyDef def in Defs(active, UIPropertyCard.Placement))
                    Row(active, def);
                if (parent.Type != UIElementType.Canvas)
                {
                    ChoreoFields.Wrapped("##ui_placed", $"{UILook.NameOf(parent.Type)} places this element. Drag it on the canvas to change its order.", Style.Color(StyleColor.TextDim));
                    return;
                }
                DrawFollow(active);
            }
        }

        private void DrawFollow(UIElementData active)
        {
            UIFollowData? follow = active.Follow;
            bool missing = follow is not null && Document.Slot(follow.Slot) is null;
            if (UIFields.Pick("Follow", "Follow", follow?.Slot ?? "None", missing ? Icon.Warning : follow is null ? Icon.None : Icon.Actor, missing ? Style.Color(StyleColor.IconWarning) : UILook.Slot,
                    "Stays over an actor of the scene, such as a name plate"))
                OpenMenu("ui.follow", new ContextMenuTarget(Icon.Actor, "Follow", active.Title), menu =>
                {
                    menu.Item("None", Icon.None, () => Do("Stop Following", () => { active.Follow = null; }));
                    menu.List("Slots", Document.Slots.Where(s => !s.IsItem).Select(s => new ContextMenu.ListItem(s.Name, Icon.Actor, () => Do($"Follow {s.Name}", () =>
                    {
                        UIFollowData made = active.Follow?.Clone() ?? new UIFollowData { OffsetY = 2.0f };
                        made.Slot = s.Name;
                        active.Follow = made;
                    }), IconColor: UILook.Slot)).ToList());
                });
            if (follow is null)
                return;
            if (ChoreoFields.Value("follow_offset", "World Offset", typeof(Vector3), null, ChoreoScripts.WriteValue(new Vector3(follow.OffsetX, follow.OffsetY, follow.OffsetZ), typeof(Vector3)) is { } text ? JsonNode.Parse(text) : null, out JsonNode? offset)
                && ChoreoScripts.ReadValue(offset?.ToJsonString(), typeof(Vector3)) is Vector3 to)
                Do("Set World Offset", () => (follow.OffsetX, follow.OffsetY, follow.OffsetZ) = (to.x, to.y, to.z));
            Gui.Tooltip("From the actor's position, in meters");
            bool hide = follow.HideBehind;
            if (Gui.Checkbox("Hide Behind Objects", ref hide))
                Do("Change Hide Behind Objects", () => follow.HideBehind = hide);
            Gui.Tooltip("Not shown while something with a collider is between the camera and the actor");
        }

        private void DrawContent(UIElementData active)
        {
            if (active.Type is UIElementType.Document or UIElementType.List)
                DrawNested(active);
            Rows(active, UIPropertyCard.Text, "Text", Icon.UIText);
            Rows(active, UIPropertyCard.Image, active.Type == UIElementType.InputIcon ? "Input Icon" : "Image", Icon.Image);
            Rows(active, UIPropertyCard.Value, "Value", Icon.UIProgress);
        }

        private void DrawNested(UIElementData active)
        {
            bool list = active.Type == UIElementType.List;
            using (RightCard(list ? "Items" : "Document", Icon.UIDocument))
            {
                if (_fields.Asset("ui.nested", list ? "Item Document" : "UI Document", "uidocument", active.Document, out string guid))
                    Do(list ? "Set Item Document" : "Set UI Document", () => { active.Document = guid; });
                if (list)
                {
                    UIBindingData? items = active.Bindings.GetValueOrDefault("Items");
                    if (UIFields.Pick("Items", "Items", items is null ? "From a script" : "~ " + items.From, items is null ? Icon.None : Icon.Link, UILook.Slot, "The list whose items it shows, one document each"))
                        OpenMenu("ui.items", new ContextMenuTarget(Icon.UIList, "Items", active.Title), menu =>
                        {
                            menu.Item("Remove Binding", Icon.Trash, () => Do("Unbind Items", () => UIEdit.Bind(Document, active, "Items", string.Empty)), enabled: items is not null);
                            menu.List("Bind To", Paths(false).Select(p => p with { Clicked = () => Do("Bind Items", () => UIEdit.Bind(Document, active, "Items", p.Keywords)) }).Select(Item).ToList(), 12);
                        });
                }
                if (active.Document.Length == 0 || UIAssetReader.Document(active.Document) is not { } inside)
                    return;
                if (ProjectService.Assets?.PathOf(active.Document) is { } path && ChoreoFields.Buttons("##open_nested", (Icon.UIDocument, "Open Its Document", "Edit it here; every place that shows it follows", true)) == 0)
                {
                    Edit(path);
                    return;
                }
                foreach (UISlotData slot in inside.Slots.Where(s => !s.IsItem && !(list && s.IsSelf)))
                {
                    string filled = active.Slots.GetValueOrDefault(slot.Name, slot.IsSelf ? UISlotData.SelfName : string.Empty);
                    if (UIFields.Pick("slot_" + slot.Name, slot.Name, filled.Length > 0 ? filled : "Empty", Icon.Actor, filled.Length > 0 ? UILook.Slot : Style.Color(StyleColor.TextDim), $"Which slot of this document goes into {slot.Name} of the other one"))
                        OpenMenu("ui.innerslot", new ContextMenuTarget(Icon.Actor, slot.Name, inside.Root.Title), menu =>
                        {
                            menu.Item("Empty", Icon.None, () => Do($"Empty {slot.Name}", () => { active.Slots.Remove(slot.Name); }));
                            menu.List("Slots", Document.Slots.Where(s => !s.IsItem).Select(s => new ContextMenu.ListItem(s.Name, Icon.Actor, () => Do($"Fill {slot.Name}", () => { active.Slots[slot.Name] = s.Name; }), IconColor: UILook.Slot)).ToList());
                        });
                }
                if (!list)
                    DrawOverrides(active, inside);
            }
        }

        private void DrawOverrides(UIElementData active, UIDocumentData inside)
        {
            foreach ((string id, JsonObject values) in active.Overrides.ToArray())
            {
                UIElementData? target = inside.Find(id);
                foreach (string name in values.Select(v => v.Key).ToArray())
                {
                    if (UICatalog.Find(name) is not { } def)
                        continue;
                    ChoreoRowMarks marks = new() { Own = true, Tooltip = target is null ? "Its element is gone" : $"Differs from {inside.Root.Title}", Revert = () => Do($"Revert {def.Label}", () => UIEdit.Override(active, inside, id, name, null)) };
                    UIFields.Marked(marks, () =>
                    {
                        if (_fields.Value($"ui.{active.Id}.{id}/{name}_{id}", def, $"{target?.Title ?? "missing"}: {def.Label}", values[name], out JsonNode? edited))
                            Do($"Set {def.Label}", () => UIEdit.Override(active, inside, id, name, edited));
                    });
                }
            }
            if (ChoreoFields.Buttons("##add_override", (Icon.Plus, "Add Override...", "Change a value of one of its elements, only here", true)) == 0)
                OpenMenu("ui.override", new ContextMenuTarget(Icon.UIDocument, "Override", active.Title), menu => menu.List("Values", inside.Elements
                    .SelectMany(e => UICatalog.Properties.Where(p => p.IsFor(e.Type) && !p.Has(UIPropertyFlags.Internal) && p.Kind != UIValueKind.Element && active.Overrides.GetValueOrDefault(e.Id)?[p.Name] is null)
                        .Select(p => new ContextMenu.ListItem($"{e.Title}: {p.Label}", UILook.IconOf(e.Type), () => Do($"Override {p.Label}", () =>
                            UIEdit.Override(active, inside, e.Id, p.Name, e.Values[p.Name] ?? (p.IsText ? string.Empty : UICatalog.Write(p, UICatalog.DefaultOf(e.Type, p.Id))))), IconColor: UILook.ColorOf(e.Type)))).ToList(), 14));
        }

        // ------------------------------------------------------------
        // Style
        // ------------------------------------------------------------

        // Normal, the states its type has, and the ones the theme, its style or a binding names.
        private List<string> StatesOf(UIElementData element)
        {
            List<string> states = new() { "Normal" };
            bool control = element.Type is UIElementType.Button or UIElementType.Slider or UIElementType.Toggle or UIElementType.Input;
            foreach (string state in UICatalog.BuiltInStates)
                if (state == "Checked" ? element.Type == UIElementType.Toggle : control || state is "Hover" or "Disabled")
                    states.Add(state);
            IEnumerable<string> named = Theme.StyleChain(element.Style).SelectMany(s => s.States.Keys).Concat(element.States.Keys)
                .Concat(element.Bindings.Keys.Where(b => b.StartsWith("State.", StringComparison.Ordinal)).Select(b => b[6..]));
            states.AddRange(named.Where(s => !UICatalog.TryState(s, out _)).Distinct());
            return states.Distinct().ToList();
        }

        private void DrawStyle(UIElementData active)
        {
            UIPropertyCard[] cards = { UIPropertyCard.Colors, UIPropertyCard.Shape };
            List<UIPropertyDef> defs = cards.SelectMany(c => Defs(active, c)).ToList();
            Gui.CardAction(Icon.Plus, "Add a state of your own, such as Low, that a value turns on");
            using CardScope card = RightCard("Style", Icon.UITheme);
            if (Gui.TakeCardAction())
                PromptState(active);
            bool missing = active.Style.Length > 0 && Theme.Style(active.Style) is null;
            if (UIFields.Pick("Style", "Style", active.Style.Length > 0 ? active.Style : "None", missing ? Icon.Warning : Icon.UITheme, missing ? Style.Color(StyleColor.IconWarning) : AssetIndex.UIThemeColor,
                    missing ? "The theme has no such style" : "How it looks, from the theme of the document"))
                OpenMenu("ui.style", new ContextMenuTarget(Icon.UITheme, "Style", active.Title), menu =>
                {
                    menu.Item("None", Icon.None, () => Each("Clear Style", _ => true, e => SetStyle(e, string.Empty)));
                    if (ProjectService.Assets?.PathOf(UIAssetReader.ThemeGuid(Document)) is { } theme)
                        menu.Item("Open UI Theme Editor", Icon.UITheme, () => UIThemeEditorPanel.Open(theme, active.Style));
                    menu.List("Styles", Theme.Styles.OrderBy(s => s.Preview == active.Type ? 0 : 1).ThenBy(s => s.Name, StringComparer.Ordinal)
                        .Select(s => new ContextMenu.ListItem(s.Name, UILook.IconOf(s.Preview), () => Each("Set Style", _ => true, e => SetStyle(e, s.Name)), Hint: s.Preview == active.Type ? null : UILook.NameOf(s.Preview))).ToList(), 12);
                });
            List<string> states = StatesOf(active);
            for (int i = 0; i < states.Count; i += 6)
            {
                string[] line = states.Skip(i).Take(6).ToArray();
                using CanvasScope canvas = Gui.Canvas("##states" + i, new Vector2(MathF.Max(Gui.AvailableSize.x, 160.0f), 24.0f));
                int at = Array.IndexOf(line, _state), picked = UIFields.Radios(canvas.Draw, Rect.FromXYWH(0.0f, 0.0f, canvas.Size.x, RowHeight), at, line.Select(UILook.NameOf).ToArray(), "Shows this state on the canvas and edits how it looks then");
                if (picked != at)
                    _state = line[picked];
            }
            if (_state != "Normal" && !UICatalog.TryState(_state, out _))
                DrawStateBinding(active);
            foreach (UIPropertyDef def in defs)
                Row(active, def);
            if (_state != "Normal")
                foreach (UIPropertyDef def in UICatalog.Properties.Where(p => p.Has(UIPropertyFlags.Styled) && p.IsFor(active.Type) && !p.Has(UIPropertyFlags.Internal) && !cards.Contains(p.Card)))
                    Row(active, def);
            bool overridden = Overrides(active).Any(), writable = ThemePath is not null;
            string locked = "The document uses the engine's own theme. Set a UI Theme in the document or the project settings first";
            int button = ChoreoFields.Buttons("##style_buttons",
                (Icon.None, "Create Style...", writable ? "Makes a style of how it looks now and uses it" : locked, writable),
                (Icon.None, "Apply to Style", !writable ? locked : overridden ? "Writes the marked values into its style, for everything that uses it" : "Nothing differs from its style", writable && overridden && !missing && active.Style.Length > 0),
                (Icon.None, "Revert All", overridden ? "Drops the marked values" : "Nothing differs from its style", overridden));
            if (button == 0)
                PromptStyle(active);
            else if (button == 1)
                ApplyToStyle(active);
            else if (button == 2)
                Each("Revert All", _ => true, e =>
                {
                    ClearOverrides(e);
                    return null;
                });
        }

        private static string? SetStyle(UIElementData element, string style)
        {
            element.Style = style;
            return null;
        }

        private void DrawStateBinding(UIElementData active)
        {
            string target = "State." + _state;
            UIBindingData? bound = active.Bindings.GetValueOrDefault(target);
            if (UIFields.Pick("StateBinding", "On While", bound is null ? "A script turns it on" : "~ " + bound.From, bound is null ? Icon.None : Icon.Link, UILook.Slot, $"The value that turns {_state} on: true, or a number other than 0"))
                OpenMenu("ui.state", new ContextMenuTarget(Icon.Link, _state, active.Title), menu =>
                {
                    menu.Item("Remove Binding", Icon.Trash, () => Do($"Unbind {_state}", () => UIEdit.Bind(Document, active, target, string.Empty)), enabled: bound is not null);
                    menu.List("Bind To", Paths(false).Select(p => p with { Clicked = () => Do($"Bind {_state}", () => UIEdit.Bind(Document, active, target, p.Keywords)) }).Select(Item).ToList(), 12);
                });
        }

        private void PromptState(UIElementData active) => CreateDialog.Open(new CreateRequest
        {
            Title = "Create State",
            Context = $"of {active.Title}",
            Name = "Low",
            DrawPreview = (draw, rect) => draw.Icon(Icon.UITheme, rect.Center, 28.0f, AssetIndex.UIThemeColor),
            Validate = name => name.Trim().Length == 0 ? "Enter a name" : StatesOf(active).Contains(name.Trim(), StringComparer.OrdinalIgnoreCase) || UICatalog.TryState(name.Trim(), out _) ? "This name is taken" : null,
            Commit = name =>
            {
                Do($"Add State {name.Trim()}", () => { active.States[name.Trim()] = new JsonObject { [UICatalog.Get(UIProperty.Color).Name] = "#ff5040" }; });
                _state = name.Trim();
                return null;
            },
        });

        private static IEnumerable<(string State, string Property)> Overrides(UIElementData element) =>
            element.States.SelectMany(s => s.Value.Select(v => (s.Key, v.Key))).Concat(element.Values.Where(v => UICatalog.Find(v.Key)?.Has(UIPropertyFlags.Styled) == true).Select(v => ("Normal", v.Key)));

        private static void ClearOverrides(UIElementData element)
        {
            foreach ((string state, string property) in Overrides(element).ToArray())
                if (state == "Normal")
                    element.Values.Remove(property);
            element.States.Clear();
        }

        private string? ThemePath => ProjectService.Assets?.PathOf(UIAssetReader.ThemeGuid(Document)) is { } path && path.StartsWith(AssetIndex.RootFolder, StringComparison.OrdinalIgnoreCase) ? path : null;

        // Edits the theme: as a draft where it is open, else it is saved at once.
        private string? EditTheme(Func<UIThemeDriver, string?> change)
        {
            if (ThemePath is not { } path)
                return "the theme can't be edited";
            UIThemeDriver? open = AssetDrafts.All.OfType<UIThemeDriver>().FirstOrDefault(d => d.Path == path);
            UIThemeDriver driver = open ?? new UIThemeDriver(path);
            try
            {
                if (driver.Error is { } error)
                    return error;
                string? refused = change(driver);
                driver.Changed();
                if (open is null && refused is null)
                    driver.Apply();
                return refused;
            }
            finally
            {
                if (open is null)
                    driver.Dispose();
            }
        }

        private static string? Take(UIThemeDriver theme, UIStyleData style, UIElementData element)
        {
            foreach ((string state, string property) in Overrides(element).ToArray())
                if (UIThemeEdit.Set(theme.Resolved, style, state, property, (state == "Normal" ? element.Values : element.States[state])[property]!.DeepClone()) is { } refused)
                    return refused;
            return null;
        }

        private void PromptStyle(UIElementData active) => CreateDialog.Open(new CreateRequest
        {
            Title = "Create Style",
            Context = $"in {Path.GetFileNameWithoutExtension(ThemePath)}",
            Name = active.Style.Length > 0 ? $"{active.Style.Split('.')[0]}.New" : $"{active.Type}.New",
            DrawPreview = (draw, rect) => draw.Icon(Icon.UITheme, rect.Center, 28.0f, AssetIndex.UIThemeColor),
            Validate = name => name.Trim().Length == 0 ? "Enter a name" : Theme.Style(name.Trim()) is not null ? "This name is taken" : null,
            Commit = name =>
            {
                string? refused = null;
                Do($"Create Style {name.Trim()}", () =>
                {
                    refused = EditTheme(theme => UIThemeEdit.AddStyle(theme.Data, theme.Resolved, name.Trim(), active.Style, active.Type, out UIStyleData? style) ?? Take(theme, style!, active));
                    if (refused is not null)
                        return;
                    active.Style = name.Trim();
                    ClearOverrides(active);
                });
                return refused;
            },
        });

        private void ApplyToStyle(UIElementData active) => Do($"Apply to {active.Style}", () =>
        {
            string? refused = EditTheme(theme => theme.Data.Style(active.Style) is { } style ? Take(theme, style, active) : $"{active.Style} belongs to the theme it is based on");
            if (refused is null)
                ClearOverrides(active);
            return refused;
        });

        // ------------------------------------------------------------
        // Interaction and the document
        // ------------------------------------------------------------

        private void DrawEvents(UIElementData active)
        {
            string[] events = UIView.EventsOf(active.Type);
            if (events.Length == 0)
                return;
            using CardScope card = RightCard("Events", Icon.Signal);
            foreach (string name in events)
            {
                string? target = active.Events.GetValueOrDefault(name), wrong = null;
                string? signal = null;
                if (UISignal.TryParse(target, out signal))
                    wrong = UIGraphs.SignalsOf(Document.Graph) is { } known && !known.Contains(signal) ? $"{signal} is not a signal of the Choreo Graph" : null;
                else if (target is not null)
                    wrong = UIPath.TryParse(target, out UIPath? path) && Document.Slot(path.Slot) is { } slot ? UIScripts.CheckPath(slot, path, true) : "Its slot is missing";
                if (UIFields.Pick("event_" + name, name, signal is not null ? $"Signal {signal}" : target ?? "None", wrong is not null ? Icon.Warning : target is null ? Icon.None : Icon.Signal, wrong is not null ? Style.Color(StyleColor.IconWarning) : UILook.Slot,
                        wrong ?? "The method of an actor it calls, or the signal it sends to the Choreo Graph. Scripts can listen to it too"))
                    OpenMenu("ui.event", new ContextMenuTarget(Icon.Signal, name, active.Title), menu =>
                    {
                        menu.Item("None", Icon.None, () => Do($"Clear {name}", () => UIEdit.Call(Document, active, name, string.Empty)));
                        if (UIGraphs.SignalsOf(Document.Graph) is { Count: > 0 } signals)
                            menu.List("Send Signal", signals.Select(s => new ContextMenu.ListItem(s, Icon.Signal, () => Do($"Set {name}", () => UIEdit.Call(Document, active, name, UISignal.Write(s))))).ToList(), 12);
                        else
                            menu.Item("Send Signal", Icon.Signal, () => { }, enabled: false, tooltip: Document.Graph.Length == 0 ? "The document has no Choreo Graph" : "The Choreo Graph has no signals");
                        if (signal is not null)
                            menu.Item("Show in Choreo Graph", Icon.Graph, () => OpenGraph(signal), tooltip: "The Graph Signal node it starts");
                        menu.List("Call", Paths(true).Select(p => p with { Clicked = () => Do($"Set {name}", () => UIEdit.Call(Document, active, name, p.Keywords)) }).Select(Item).ToList(), 12);
                    });
            }
        }

        private void DrawDocument()
        {
            using CardScope card = RightCard("Document", Icon.UIDocument);
            if (_fields.Asset("ui.theme", "Theme", "uitheme", Document.Theme, out string theme))
                Do("Set Theme", () => { Document.Theme = theme; });
            Gui.Tooltip("None = the theme of the project (Project Settings > UI)");
            if (_fields.Asset("ui.graph", "Choreo Graph", "choreograph", Document.Graph, out string graph))
                Do("Set Choreo Graph", () => { Document.Graph = graph; });
            Gui.Tooltip("The flows of the document: what happens when it opens, closes and is used. It runs while the document is open");
            if (Document.Graph.Length == 0 && ChoreoFields.Buttons("##create_graph", (Icon.Graph, "Create Choreo Graph...", "Makes a graph for this document, next to it", true)) == 0)
                CreateGraph();
            if (_fields.Asset("ui.controls", "Control Profile", "controls", Document.Controls, out string controls))
                Do("Set Control Profile", () => { Document.Controls = controls; });
            Gui.Tooltip("Active while the document is open. A pressed control sends the Choreo Graph the signal of its name");
            if (UIFields.Radio("Scaling", "Scaling", (int)Document.Scaling, new[] { "Scale", "Fixed Pixels" }, "Scale: grows with the screen. Fixed Pixels: as many pixels as it says on every screen", out int scaling))
                Do("Set Scaling", () => Document.Scaling = (UIScaling)scaling);
            if (Document.Scaling == UIScaling.Scale)
            {
                if (ChoreoFields.Value("reference", "Reference Size", typeof(Vector2), null, ChoreoScripts.WriteValue(new Vector2(Document.ReferenceWidth, Document.ReferenceHeight), typeof(Vector2)) is { } text ? JsonNode.Parse(text) : null, out JsonNode? size)
                    && ChoreoScripts.ReadValue(size?.ToJsonString(), typeof(Vector2)) is Vector2 to)
                    Do("Set Reference Size", () => (Document.ReferenceWidth, Document.ReferenceHeight) = (MathF.Max(to.x, 0.0f), MathF.Max(to.y, 0.0f)));
                Gui.Tooltip("The screen it is made for. 0 = the size of the project (Project Settings > UI)");
            }
            Flag("Modal", Document.Modal, on => Document.Modal = on, "What is below gets no input while it is open");
            Flag("Close on Back", Document.CloseOnBack, on => Document.CloseOnBack = on, "Esc, or B on a gamepad, closes it");
            Flag("Show Mouse", Document.Pointer, on => Document.Pointer = on, "The mouse cursor is free while it is open, even when the game hides it");
            Flag("Game Time", Document.GameTime, on => Document.GameTime = on, "Its animations slow down and stop with the game. Off: they go on while the game is paused");
            Flag("Right to Left", Document.RightToLeft, on => Document.RightToLeft = on, "Mirrors Start and End, for languages written from right to left");
        }

        // Opens the document's graph, or makes one first.
        private void OpenGraph(string? signal = null)
        {
            if (Document.Graph.Length == 0)
            {
                CreateGraph();
                return;
            }
            if (ProjectService.Assets?.PathOf(Document.Graph) is not { } path)
                return;
            ChoreoGraphEditorPanel panel = ChoreoGraphEditorPanel.Open(path);
            if (signal is not null)
                panel.View.ShowSignal(signal);
        }

        private void CreateGraph()
        {
            if (Driver is not { } driver)
                return;
            int slash = driver.Path.LastIndexOf('/');
            AssetCreate.ChoreoGraphFor(slash > 0 ? driver.Path[..slash] : AssetIndex.RootFolder, driver.Name, UIGraphs.Create(Document), path =>
            {
                if (ProjectService.Assets?.GuidOf(path) is { } guid)
                {
                    Do("Create Choreo Graph", () => { Document.Graph = guid; });
                    OpenGraph();
                }
            });
        }

        private void Flag(string label, bool value, Action<bool> set, string tooltip)
        {
            bool on = value;
            if (Gui.Checkbox(label, ref on))
                Do($"Change {label}", () => set(on));
            Gui.Tooltip(tooltip);
        }

        private void DrawIssuesAndTags()
        {
            List<UIIssue> issues = Issues;
            using (RightCard(issues.Count == 0 ? "Issues" : $"Issues ({issues.Count})", issues.Count == 0 ? Icon.Info : Icon.Warning))
            {
                if (issues.Count == 0)
                    ChoreoFields.Wrapped("##no_issues", "Nothing wrong found", Style.Color(StyleColor.TextDim));
                foreach (UIIssue issue in issues.Take(20))
                    ChoreoFields.Wrapped("##issue_" + issue, issue.ToString(), issue.Error ? ChoreoGraphView.IssueColor : Style.Color(StyleColor.IconWarning));
            }
            if (ProjectService.Assets is { } assets)
                using (RightCard("Tags", Icon.Tag))
                    _tags.OnDraftGUI(assets.Tags, assets.Index, Driver!.Tags);
        }
    }
}
