// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;
using Row = xgEditor.CoreCLR.ChoreoRows.Row;

namespace xgEditor.CoreCLR
{
    // The left column: Tools, Pages, Slots, Blackboard, Signals, Step Assets, Breakpoints and Tags.
    public sealed partial class ChoreoGraphView
    {
        private readonly TagField _tags = new("##cg_tags", TagFieldMode.Asset);
        private readonly ChoreoRows _pageRows = new("##cg_page_rows", true);
        private readonly ChoreoRows _slotRows = new("##cg_slot_rows");
        private readonly ChoreoRows _entryRows = new("##cg_entry_rows");
        private readonly ChoreoRows _signalRows = new("##cg_signal_rows");
        private readonly ChoreoRows _assetRows = new("##cg_asset_rows");
        private readonly ChoreoRows _breakpointRows = new("##cg_breakpoint_rows");
        private readonly HashSet<string> _closedPages = new();
        private bool _draggingSlot;

        private void DrawLeft()
        {
            DrawTools();
            if (Driver is not { Error: null })
                return;
            IReadOnlyList<ChoreoHostCards> added = _host?.Cards ?? Array.Empty<ChoreoHostCards>();
            int tags = 4 + added.Count;
            if (_leftTab is 0 or 1)
            {
                DrawPages();
                DrawSignals();
                DrawBreakpoints();
            }
            if (_leftTab is 0 or 2)
            {
                DrawSlots();
                DrawBlackboard();
            }
            if (_leftTab is 0 or 3)
                DrawStepAssets();
            for (int i = 0; i < added.Count; i++)
                if (_leftTab == 0 || _leftTab == 4 + i)
                    added[i].Draw();
            if ((_leftTab == 0 || _leftTab == tags) && ProjectService.Assets is { } assets)
                using (Gui.Card("##cg_tags_card", "Tags", Icon.Tag, null, Style.Color(StyleColor.Icon)))
                    _tags.OnDraftGUI(assets.Tags, assets.Index, Driver.Tags);
            if (_draggingSlot && !Gui.MouseDown())
            {
                _draggingSlot = false;
                DragPayload.Release();
            }
        }

        private int _leftTab;

        // The tabs on the right edge of the left column. What a host adds goes between Step Assets and Tags.
        private void DrawLeftTabs(float height)
        {
            Color32 icon = Style.Color(StyleColor.Icon);
            List<SideTab> tabs = new()
            {
                SideTab.All("Everything of this column"),
                new SideTab("Graph: Pages, Signals and Breakpoints", Icon.Graph, AssetIndex.ChoreoGraphColor) { DividerBefore = true },
                new SideTab("Data: Slots and Blackboard", Icon.Data, UILook.Slot),
                new SideTab("Step Assets", Icon.StepAsset, icon),
            };
            foreach (ChoreoHostCards added in _host?.Cards ?? Array.Empty<ChoreoHostCards>())
                tabs.Add(new SideTab(added.Tooltip, added.Icon, added.Color) { DividerBefore = tabs.Count == 4 });
            tabs.Add(new SideTab("Tags", Icon.Tag, icon) { DividerBefore = true });
            _leftTab = Math.Clamp(_leftTab, 0, tabs.Count - 1);
            SideTabs.Draw("##cg_left_tabs", height, TabEdge.Right, tabs, ref _leftTab);
        }

        private static CardScope LeftCard(string id, string title, Icon icon) => Gui.Card(id, title, icon, null, Style.Color(StyleColor.Icon));

        // ------------------------------------------------------------
        // Tools
        // ------------------------------------------------------------

        private void DrawTools()
        {
            using (LeftCard("##cg_tools", "Tools", Icon.Settings))
            {
                bool usable = Driver is { Error: null };
                bool dirty = Driver?.HasPendingChanges == true;
                float width = MathF.Max(Gui.AvailableSize.x, 100.0f), half = width * 0.5f, step = RowHeight + 2.0f;
                using CanvasScope canvas = Gui.Canvas("##cg_tool_buttons", new Vector2(width, step * 2.0f));
                Painter draw = canvas.Draw;
                if (ToggleButton.Draw(draw, "##save", Rect.FromXYWH(1.0f, 0.0f, half - 2.0f, RowHeight), Icon.Save, null, "Save", null,
                        dirty ? "Write the graph and the Step assets changed here" : "No unsaved changes", false, dirty, dirty ? ToggleDot.Accent : ToggleDot.None).Clicked() && dirty)
                    Driver!.Apply();
                if (ToggleButton.Draw(draw, "##revert", Rect.FromXYWH(half + 1.0f, 0.0f, half - 2.0f, RowHeight), Icon.None, null, "Revert", null,
                        "Drop the unsaved changes. Undo brings them back", false, dirty, ToggleDot.None).Clicked() && dirty)
                {
                    using (ChoreoUndoSource.Current?.Group("Revert"))
                        Driver!.Revert();
                }
                if (ToggleButton.Draw(draw, "##save_as", Rect.FromXYWH(1.0f, step, width - 2.0f, RowHeight), Icon.File, null, "Save As...", null,
                        "Save a copy and edit it", false, usable, ToggleDot.None).Clicked() && usable)
                    SaveAs();
            }
        }

        public void SaveAs()
        {
            if (Driver is not { Error: null } driver)
                return;
            int slash = driver.Path.LastIndexOf('/');
            SaveAsDialog.Open(new SaveAsRequest
            {
                Title = "Save Choreo Graph As",
                Context = driver.Path,
                Name = driver.Name + " copy",
                Extension = ChoreoGraphAsset.Extension,
                Folder = slash > 0 ? driver.Path[..slash] : AssetIndex.RootFolder,
                DrawPreview = (draw, rect) => draw.Icon(Icon.Graph, rect.Center, 28.0f, AssetIndex.ChoreoGraphColor),
                Commit = path =>
                {
                    if (!driver.SaveAs(path))
                        return "The graph couldn't be saved (see the Console)";
                    Switch(path);
                    return null;
                },
            });
        }

        // ------------------------------------------------------------
        // Pages
        // ------------------------------------------------------------

        private void DrawPages()
        {
            Gui.CardAction(Icon.Plus, "Add a page");
            using CardScope card = LeftCard("##cg_pages", "Pages", Icon.Graph);
            if (Gui.TakeCardAction())
                PromptPage();
            List<(ChoreoPage Page, int Depth)> pages = new();
            void Add(string parent, int depth)
            {
                foreach (ChoreoPage page in ChoreoEdit.Subpages(Graph, parent))
                {
                    pages.Add((page, depth));
                    if (!_closedPages.Contains(page.Id))
                        Add(page.Id, depth + 1);
                }
            }
            Add(string.Empty, 0);
            _pageRows.Draw(pages.Select(p => new Row(p.Page.Name, p.Page.IsSubpage ? Icon.Subpage : Icon.Graph, p.Page.IsSubpage ? Style.Color(StyleColor.Icon) : AssetIndex.ChoreoGraphColor,
                Graph.Nodes.Count(n => n.Page == p.Page.Id && !ChoreoEdit.IsFixed(n)).ToString(), p.Page.Id == _page, Depth: p.Depth,
                HasChildren: ChoreoEdit.Subpages(Graph, p.Page.Id).Any(), Open: !_closedPages.Contains(p.Page.Id))).ToList());
            if (_pageRows.Toggled is >= 0 and int toggled && !_closedPages.Remove(pages[toggled].Page.Id))
                _closedPages.Add(pages[toggled].Page.Id);
            int picked = Math.Max(_pageRows.Clicked, _pageRows.IconClicked);
            if (picked >= 0)
            {
                ShowPage(pages[picked].Page.Id);
                SelectItem(ItemKind.Page, pages[picked].Page.Id);
            }
            if (_pageRows.DoubleClicked >= 0)
                RenamePage(pages[_pageRows.DoubleClicked].Page);
            if (_pageRows.RightClicked >= 0)
            {
                ChoreoPage page = pages[_pageRows.RightClicked].Page;
                OpenMenu("choreo.pages", new ContextMenuTarget(page.IsSubpage ? Icon.Subpage : Icon.Graph, page.Name, null, AssetIndex.ChoreoGraphColor), menu => PageEntries(menu, page));
            }
        }

        private void PageEntries(ContextMenu menu, ChoreoPage page)
        {
            string? stays = ChoreoEdit.RemovePageProblem(Graph, page.Id);
            menu.Item("Rename...", Icon.None, () => RenamePage(page));
            if (page.IsSubpage && Graph.TerminusOf(page.Id) is { } terminus)
                menu.Item("Show Terminus", Icon.Subpage, () => GoTo(terminus.Id));
            menu.Separator();
            menu.Item(page.IsSubpage ? "Remove Subpage" : "Remove Page", Icon.Trash, () => RemovePage(page), enabled: stays is null, tooltip: stays);
        }

        private void PromptPage()
        {
            ChoreoGraphData graph = Graph;
            CreateDialog.Open(new CreateRequest
            {
                Title = "Create Page",
                Context = $"in {Driver!.Name}",
                Name = CreateDialog.FreeName("New Page", n => graph.Pages.Exists(p => string.Equals(p.Name, n, StringComparison.OrdinalIgnoreCase))),
                DrawPreview = (draw, rect) => draw.Icon(Icon.Graph, rect.Center, 28.0f, AssetIndex.ChoreoGraphColor),
                Validate = name => ChoreoEdit.PageNameProblem(graph, name),
                Commit = name =>
                {
                    ChoreoPage page = new() { Name = name.Trim() };
                    Do($"Add Page {page.Name}", g => g.Pages.Add(page));
                    ShowPage(page.Id);
                    return null;
                },
            });
        }

        private void RenamePage(ChoreoPage page) => RenameDialog.Open(new RenameRequest
        {
            Title = page.IsSubpage ? "Rename Subpage" : "Rename Page",
            Context = $"in {Driver!.Name}",
            Name = page.Name,
            DrawPreview = (draw, rect) => draw.Icon(page.IsSubpage ? Icon.Subpage : Icon.Graph, rect.Center, 28.0f, AssetIndex.ChoreoGraphColor),
            Validate = name => ChoreoEdit.PageNameProblem(Graph, name, page.Id),
            Commit = name =>
            {
                Do("Rename Page", _ => page.Name = name.Trim());
                return null;
            },
        });

        private void RemovePage(ChoreoPage page)
        {
            int nodes = ChoreoEdit.Below(Graph, page.Id).Append(page).DistinctBy(p => p.Id).Sum(p => Graph.Nodes.Count(n => n.Page == p.Id && !ChoreoEdit.IsFixed(n)));
            void Remove() => Do($"Remove Page {page.Name}", graph => ChoreoEdit.RemovePage(graph, page.Id));
            if (nodes == 0)
            {
                Remove();
                return;
            }
            ConfirmDialog.Open(new ConfirmRequest
            {
                Title = page.IsSubpage ? "Remove Subpage" : "Remove Page",
                Message = $"This also removes its {nodes} {(nodes == 1 ? "node" : "nodes")}, with those on its subpages.",
                YesLabel = "Remove",
                NoLabel = "Cancel",
                DrawPreview = (draw, rect) => draw.Icon(Icon.Graph, rect.Center, 28.0f, AssetIndex.ChoreoGraphColor),
                Confirm = Remove,
            });
        }

        // ------------------------------------------------------------
        // Slots and Blackboard
        // ------------------------------------------------------------

        private static string FilledBy(ChoreoSlotSource source) => source switch
        {
            ChoreoSlotSource.Step => "step",
            ChoreoSlotSource.Code => "code",
            _ => "choreo driver",
        };

        private static ComponentIcon TypeIcon(string type)
        {
            if (type.Length > 0 && ComponentCatalog.Types.FirstOrDefault(t => t.Key == type) is { } found)
                return ComponentIcons.Get(found.Type);
            return new ComponentIcon(type.Length > 0 ? Icon.Warning : Icon.Actor, null, Style.Color(type.Length > 0 ? StyleColor.IconWarning : StyleColor.IconObject));
        }

        private void DrawSlots()
        {
            Gui.CardAction(Icon.Plus, "Add a slot");
            using CardScope card = LeftCard("##cg_slots", "Slots", Icon.Actor);
            if (Gui.TakeCardAction())
                PromptNew("Create Slot", "New Slot", Icon.Actor, Graph.Slots.Select(s => s.Name), name =>
                {
                    ChoreoSlot slot = new() { Name = name };
                    Do($"Add Slot {name}", graph => graph.Slots.Add(slot));
                    SelectItem(ItemKind.Slot, slot.Id);
                });
            bool live = _play.Shown is not null;
            _slotRows.Draw(Graph.Slots.Select(slot =>
            {
                string? holds = live ? _play.Slot(slot.Id) : null;
                string detail = holds is not null ? holds.Length > 0 ? holds : "empty" : slot.IsSelf ? "owner" : slot.Many ? $"{FilledBy(slot.FilledBy)}, many" : FilledBy(slot.FilledBy);
                return new Row(slot.Name, TypeIcon(slot.Type).Icon, SlotColor(slot.Id), detail, _item == new Item(ItemKind.Slot, slot.Id),
                    Tooltip: $"{(slot.Type.Length > 0 ? ChoreoCatalog.ShortName(slot.Type) : "Any actor")}{(slot.Description.Length > 0 ? "\n" + slot.Description : string.Empty)}\nDrag it onto a Step to set its slot");
            }).ToList());
            int picked = Math.Max(_slotRows.Clicked, _slotRows.IconClicked);
            if (picked >= 0)
                SelectItem(ItemKind.Slot, Graph.Slots[picked].Id);
            if (_slotRows.Dragged >= 0)
            {
                ChoreoSlot dragged = Graph.Slots[_slotRows.Dragged];
                DragPayload.Begin("choreo", new object[] { new SlotDrag(dragged.Id) }, dragged.Name, Icon.Actor, SlotColor(dragged.Id));
                _draggingSlot = true;
            }
            if (_slotRows.RightClicked >= 0)
            {
                ChoreoSlot slot = Graph.Slots[_slotRows.RightClicked];
                OpenMenu("choreo.slot", new ContextMenuTarget(Icon.Actor, slot.Name, null, SlotColor(slot.Id)), menu =>
                {
                    menu.Item("Create Step Script...", Icon.CSharpFile, () => ChoreoStepScript.Open(slot.Type), tooltip: "A new Step that gets this slot's type");
                    UserEntries(menu, Scope.SlotUsers(slot.Id));
                    menu.Separator();
                    menu.Item("Move Up", Icon.None, () => MoveSlot(slot, -1), enabled: Graph.Slots.IndexOf(slot) > 1);
                    menu.Item("Move Down", Icon.None, () => MoveSlot(slot, 1), enabled: !slot.IsSelf && Graph.Slots.IndexOf(slot) < Graph.Slots.Count - 1);
                    menu.Item("Remove Slot", Icon.Trash, () => RemoveSlot(slot), enabled: !slot.IsSelf, tooltip: slot.IsSelf ? "Self is always the actor with the Choreo Driver" : null);
                });
            }
        }

        private void MoveSlot(ChoreoSlot slot, int offset) => Do("Move Slot", graph =>
        {
            int at = graph.Slots.IndexOf(slot);
            graph.Slots.RemoveAt(at);
            graph.Slots.Insert(Math.Clamp(at + offset, 1, graph.Slots.Count), slot);
        });

        private void UserEntries(ContextMenu menu, List<ChoreoNode> users)
        {
            if (users.Count > 0)
                menu.List("Used By", users.Select(n => new ContextMenu.ListItem(TitleOf(n.Id), IconOf(n), () => GoTo(n.Id), Hint: PageName(n.Page))).ToList());
        }

        private string UserLines(IEnumerable<ChoreoNode> users) => string.Join("\n", users.Take(8).Select(n => $"{TitleOf(n.Id)}  ({PageName(n.Page)})")) + (users.Count() > 8 ? "\n..." : string.Empty);

        private void RemoveSlot(ChoreoSlot slot)
        {
            List<ChoreoNode> users = Scope.SlotUsers(slot.Id);
            void Remove() => Do($"Remove Slot {slot.Name}", graph => ChoreoEdit.RemoveSlot(graph, slot.Id));
            if (users.Count == 0)
                Remove();
            else
                Ask($"Remove Slot {slot.Name}", $"{users.Count} {(users.Count == 1 ? "node uses" : "nodes use")} it and would go to Self:", UserLines(users), "Remove", Remove);
        }

        private void RemoveEntry(ChoreoEntry entry)
        {
            List<ChoreoNode> users = Scope.EntryUsers(entry.Id);
            void Remove() => Do($"Remove {entry.Name}", graph => ChoreoEdit.RemoveEntry(graph, entry.Id));
            if (users.Count == 0)
                Remove();
            else
                Ask($"Remove {entry.Name}", $"{users.Count} {(users.Count == 1 ? "node uses" : "nodes use")} it and would go back to their own values:", UserLines(users), "Remove", Remove);
        }

        private static void Ask(string title, string message, string detail, string yes, Action confirm) => ConfirmDialog.Open(new ConfirmRequest
        {
            Title = title,
            Message = message,
            Detail = detail,
            YesLabel = yes,
            NoLabel = "Cancel",
            DrawPreview = (draw, rect) => draw.Icon(Icon.Warning, rect.Center, 28.0f, Style.Color(StyleColor.IconWarning)),
            Confirm = confirm,
        });

        private void PromptNew(string title, string suggested, Icon icon, IEnumerable<string> taken, Action<string> create)
        {
            string[] names = taken.ToArray();
            CreateDialog.Open(new CreateRequest
            {
                Title = title,
                Context = $"in {Driver!.Name}",
                Name = CreateDialog.FreeName(suggested, n => names.Contains(n, StringComparer.OrdinalIgnoreCase)),
                DrawPreview = (draw, rect) => draw.Icon(icon, rect.Center, 28.0f, Style.Color(StyleColor.Icon)),
                Validate = name => name.Trim().Length == 0 ? "Enter a name" : names.Contains(name.Trim(), StringComparer.OrdinalIgnoreCase) ? "This name is taken" : null,
                Commit = name =>
                {
                    create(name.Trim());
                    return null;
                },
            });
        }

        private void DrawBlackboard()
        {
            Gui.CardAction(Icon.Plus, "Add an entry");
            using CardScope card = LeftCard("##cg_blackboard", "Blackboard", Icon.Data);
            if (Gui.TakeCardAction())
                PromptNew("Create Blackboard Entry", "New Value", Icon.Data, Graph.Blackboard.Select(e => e.Name), name =>
                {
                    ChoreoEntry entry = new() { Name = name, Value = 0.0f };
                    Do($"Add {name}", graph => graph.Blackboard.Add(entry));
                    SelectItem(ItemKind.Entry, entry.Id);
                });
            bool live = _play.Shown is not null;
            _entryRows.Draw(Graph.Blackboard.Select(entry => new Row(entry.Name, Icon.Data, Style.Color(StyleColor.IconData), live && _play.Entry(entry.Id) is { } now ? now : ValueText(entry.Value),
                _item == new Item(ItemKind.Entry, entry.Id), Tooltip: $"{ChoreoCatalog.ShortName(entry.Type)}{(entry.Tooltip.Length > 0 ? "\n" + entry.Tooltip : string.Empty)}")).ToList());
            int picked = Math.Max(_entryRows.Clicked, _entryRows.IconClicked);
            if (picked >= 0)
                SelectItem(ItemKind.Entry, Graph.Blackboard[picked].Id);
            if (_entryRows.RightClicked >= 0)
            {
                ChoreoEntry entry = Graph.Blackboard[_entryRows.RightClicked];
                OpenMenu("choreo.entry", new ContextMenuTarget(Icon.Data, entry.Name, ChoreoCatalog.ShortName(entry.Type), Style.Color(StyleColor.IconData)), menu =>
                {
                    UserEntries(menu, Scope.EntryUsers(entry.Id));
                    menu.Separator();
                    menu.Item("Remove Entry", Icon.Trash, () => RemoveEntry(entry));
                });
            }
        }

        // ------------------------------------------------------------
        // Signals, Step assets, breakpoints
        // ------------------------------------------------------------

        private void DrawSignals()
        {
            using CardScope card = LeftCard("##cg_signals", "Signals", Icon.Signal);
            DrawSignalEnum("Signals");
            List<(ChoreoNode Node, string Signal)> lost = Scope.LostSignals(Graph.Signals);
            if (Scope.Catalog.SignalEnum(Graph.Signals) is not { } signals)
            {
                if (lost.Count == 0)
                    return;
                signals = new ChoreoSignalsDesc();
            }
            List<Row> rows = signals.Values.Select(value =>
            {
                int uses = Graph.Nodes.Count(n => n.Signal == value.Name || n.Signals.Exists(s => s.Name == value.Name));
                return new Row(value.Name, Icon.Signal, new Color32(95, 184, 165, 255), uses > 0 ? uses.ToString() : string.Empty);
            }).ToList();
            rows.AddRange(lost.Select(l => new Row(l.Signal, Icon.Warning, IssueColor, $"missing, {TitleOf(l.Node.Id)}", Tooltip: "Used, but not in the graph's enum. Click to show the node")));
            if (rows.Count == 0)
                return;
            _signalRows.Draw(rows, 8);
            int picked = Math.Max(_signalRows.Clicked, _signalRows.IconClicked);
            if (picked < 0)
                return;
            if (picked >= signals.Values.Count)
                GoTo(lost[picked - signals.Values.Count].Node.Id);
            else if (Graph.Nodes.FirstOrDefault(n => n.Signal == signals.Values[picked].Name || n.Signals.Exists(s => s.Name == signals.Values[picked].Name)) is { } user)
                GoTo(user.Id);
        }

        // Picks the enum whose values are this graph's signals; asks when signals in use would stop working.
        private void DrawSignalEnum(string label)
        {
            ChoreoCatalog catalog = Scope.Catalog;
            List<string> names = new() { "None" };
            names.AddRange(catalog.Signals.Select(s => s.Name));
            int at = catalog.SignalEnum(Graph.Signals) is { } current ? catalog.Signals.IndexOf(current) + 1 : 0;
            if (at == 0 && Graph.Signals.Length > 0)
            {
                names.Add($"{ChoreoCatalog.ShortName(Graph.Signals)} (missing)");
                at = names.Count - 1;
            }
            int before = at;
            if (Gui.Combo(label, ref at, names) && at != before && at <= catalog.Signals.Count)
            {
                string key = at == 0 ? string.Empty : catalog.Signals[at - 1].Key;
                List<(ChoreoNode Node, string Signal)> lost = Scope.LostSignals(key).Except(Scope.LostSignals(Graph.Signals)).ToList();
                void Set() => Do("Change Signals", graph => graph.Signals = key);
                if (lost.Count == 0)
                    Set();
                else
                    Ask("Change Signals", $"{lost.Count} {(lost.Count == 1 ? "signal in use isn't" : "signals in use aren't")} in {names[at]} and would stop working:",
                        string.Join("\n", lost.Take(8).Select(l => $"{l.Signal}  on {TitleOf(l.Node.Id)}  ({PageName(l.Node.Page)})")) + (lost.Count > 8 ? "\n..." : string.Empty), "Change", Set);
            }
            Gui.Tooltip("An enum of the project marked [Signal]. Steps send its values");
        }

        private void DrawStepAssets()
        {
            using CardScope card = LeftCard("##cg_step_assets", "Step Assets", Icon.StepAsset);
            List<IGrouping<string, ChoreoNode>> assets = Graph.Nodes.Where(n => n.Asset.Length > 0).GroupBy(n => n.Asset).OrderBy(g => ChoreoGraphDriver.StepName(g.Key), StringComparer.OrdinalIgnoreCase).ToList();
            if (assets.Count == 0)
            {
                Gui.Label("None used here yet.");
                return;
            }
            _assetRows.Draw(assets.Select(g => new Row(ChoreoGraphDriver.StepName(g.Key), Icon.StepAsset, Scope.Asset(g.Key) is null ? IssueColor : new Color32(165, 140, 216, 255),
                g.Count() == 1 ? "1 use" : $"{g.Count()} uses", Tooltip: "Click to show where it is used, right-click for more")).ToList());
            int picked = Math.Max(_assetRows.Clicked, _assetRows.IconClicked);
            if (picked >= 0)
            {
                List<ChoreoNode> users = assets[picked].ToList();
                int next = users.FindIndex(n => _canvas.SelectedNodes.Contains(n.Id)) + 1;
                GoTo(users[next % users.Count].Id);
            }
            if (_assetRows.RightClicked >= 0)
            {
                IGrouping<string, ChoreoNode> asset = assets[_assetRows.RightClicked];
                OpenMenu("choreo.asset", new ContextMenuTarget(Icon.StepAsset, ChoreoGraphDriver.StepName(asset.Key)), menu =>
                {
                    menu.Item("Open Step Asset", Icon.StepAsset, () => ShowStepAsset(asset.Key), enabled: Scope.Asset(asset.Key) is not null);
                    UserEntries(menu, asset.ToList());
                });
            }
        }

        private void DrawBreakpoints()
        {
            List<(string Node, bool On)> marks = User.Breakpoints.Where(b => Graph.FindNode(b.Node) is not null).ToList();
            if (marks.Count > 0)
                Gui.CardMenu("Turn all off or remove them");
            using CardScope card = LeftCard("##cg_breakpoints", "Breakpoints", Icon.None);
            if (marks.Count > 0)
            {
                if (Gui.TakeCardMenu())
                    OpenMenu("choreo.breakpoints", new ContextMenuTarget(Icon.Pause, "Breakpoints"), menu =>
                    {
                        bool any = marks.Exists(m => m.On);
                        menu.Item(any ? "Turn All Off" : "Turn All On", Icon.None, () => ChangeBreakpoints(any ? "Turn Breakpoints Off" : "Turn Breakpoints On", list =>
                        {
                            for (int i = 0; i < list.Count; i++)
                                list[i] = (list[i].Node, !any);
                        }));
                        menu.Item("Remove All", Icon.Trash, () => ChangeBreakpoints("Remove Breakpoints", list => list.Clear()));
                    });
            }
            if (marks.Count == 0)
            {
                Gui.Label("F9 on a node adds one.");
                return;
            }
            _breakpointRows.Draw(marks.Select(m => new Row(TitleOf(m.Node), Icon.Sphere, m.On ? IssueColor : Style.Color(StyleColor.TextDim), PageName(Graph.FindNode(m.Node)!.Page), Dim: !m.On,
                Tooltip: "Click to show the node, click the dot to turn it off or on")).ToList());
            if (_breakpointRows.Clicked >= 0)
                GoTo(marks[_breakpointRows.Clicked].Node);
            if (_breakpointRows.IconClicked >= 0)
            {
                string id = marks[_breakpointRows.IconClicked].Node;
                ChangeBreakpoints("Turn Breakpoint On or Off", list =>
                {
                    int at = list.FindIndex(b => b.Node == id);
                    list[at] = (id, !list[at].On);
                });
            }
        }
    }
}
