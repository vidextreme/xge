// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;
using xg.ui;
using Row = xgEditor.CoreCLR.ChoreoRows.Row;

namespace xgEditor.CoreCLR
{
    // The left panel: Palette, Elements and Slots, with their tabs on its right edge.
    public sealed partial class UIDesignerPanel
    {
        private sealed record PaletteDrag(UIElementType Type);
        private sealed record ElementDrag(string[] Ids);

        private const string PreviewPopup = "ui_preview_actor";

        private readonly ChoreoRows _tree = new("##ui_tree", true);
        private readonly HashSet<string> _closed = new();
        // Hidden here only, by their eye.
        private readonly HashSet<string> _hidden = new();
        // The actor of the open scenes each slot is shown with, by slot id.
        private readonly Dictionary<string, ActorID> _previewed = new();
        private readonly ActorPicker _actorPicker = new();
        private readonly ComponentPicker _slotType = new();
        private int _leftTab;
        private bool _draggingPalette;
        private bool _reveal;
        private string _pickingSlot = string.Empty;
        private string _typingSlot = string.Empty;
        private Vector2 _slotPopupAt;

        private void DrawLeft(float width, float height)
        {
            using (var area = Gui.ScrollArea("##ui_left", new Vector2(width, height), ScrollAreaFlags.Padded))
            {
                if (area.IsOpen)
                {
                    ChoreoGraphEditorPanel.FillBackground();
                    if (Driver is { Error: null })
                    {
                        if (_leftTab is 0 or 1)
                            DrawPalette();
                        if (_leftTab is 0 or 2)
                            DrawElements(_leftTab == 2 ? MathF.Max(height - 60.0f, 120.0f) : 0.0f);
                        if (_leftTab is 0 or 3)
                            DrawSlots();
                    }
                }
            }
            SideTab[] tabs =
            {
                SideTab.All("Everything of this panel"),
                new SideTab("Palette: what can be added", Icon.Plus, Style.Color(StyleColor.Icon)) { DividerBefore = true },
                new SideTab("Elements of the document", Icon.Hierarchy, UILook.LayoutColor),
                new SideTab("Slots: the actors its values come from", Icon.Actor, UILook.Slot),
            };
            _leftTab = Math.Clamp(_leftTab, 0, tabs.Length - 1);
            SideTabs.Draw("##ui_left_tabs", height, TabEdge.Right, tabs, ref _leftTab);
        }

        // ------------------------------------------------------------
        // Palette
        // ------------------------------------------------------------

        private UIElementType? _pressedType;
        private Vector2 _pressedAt;

        private void DrawPalette()
        {
            using CardScope card = Gui.Card("##ui_palette", "Palette", Icon.Plus, null, Style.Color(StyleColor.Icon));
            foreach ((string name, UIElementType[] types) in UILook.Groups)
            {
                Gui.Label(name);
                float width = MathF.Max(Gui.AvailableSize.x, 120.0f), cell = MathF.Floor(width * 0.5f), step = RowHeight + 3.0f;
                using CanvasScope canvas = Gui.Canvas("##palette_" + name, new Vector2(width, (types.Length + 1) / 2 * step));
                for (int i = 0; i < types.Length; i++)
                {
                    UIElementType type = types[i];
                    Rect rect = Rect.FromXYWH(i % 2 * cell, i / 2 * step, cell - 3.0f, RowHeight);
                    Result hit = ToggleButton.Draw(canvas.Draw, $"##{type}", rect, UILook.IconOf(type), UILook.ColorOf(type), ChoreoGraphEditorPanel.Fit(UILook.NameOf(type), cell - 34.0f), null,
                        $"{UICatalog.Describe(type)}\nClick to add it to {(Active is { } into ? into.Title : "the document")}, or drag it to a place", false, true, ToggleDot.None);
                    Vector2 mouse = Gui.MousePosition;
                    if ((hit & Result.Active) != 0 && _pressedType is null && !_draggingPalette)
                        (_pressedType, _pressedAt) = (type, mouse);
                    if (_pressedType == type && Gui.MouseDown() && MathF.Abs(mouse.x - _pressedAt.x) + MathF.Abs(mouse.y - _pressedAt.y) > 6.0f)
                    {
                        DragPayload.Begin("ui_designer", new object[] { new PaletteDrag(type) }, UILook.NameOf(type), UILook.IconOf(type), UILook.ColorOf(type));
                        _draggingPalette = true;
                        _pressedType = null;
                    }
                    if (hit.Clicked() && !_draggingPalette)
                        AddElement(type);
                }
            }
            if (!Gui.MouseDown())
                _pressedType = null;
        }

        // ------------------------------------------------------------
        // Elements
        // ------------------------------------------------------------

        private HashSet<string> SlotsOf(UIElementData element)
        {
            HashSet<string> slots = new();
            void Add(string path)
            {
                if (UIPath.TryParse(path, out UIPath? read))
                    slots.Add(read.Slot);
            }
            foreach (UIBindingData binding in element.Bindings.Values)
                Add(binding.From);
            foreach (string target in element.Events.Values)
                Add(target);
            foreach (string inner in element.Slots.Values)
                slots.Add(inner);
            if (element.Follow is { } follow)
                slots.Add(follow.Slot);
            foreach (UIProperty property in new[] { UIProperty.Text, UIProperty.Placeholder })
                if (UICatalog.TryRead(UICatalog.Get(property), element.Values[UICatalog.Get(property).Name], out UIValue text, out _) && text.Text is { Length: > 0 } words)
                    foreach (UITemplate.Part part in UITemplate.Parse(words).Parts)
                        if (part.Path is not null)
                            slots.Add(part.Path.Slot);
            return slots;
        }

        private void DrawElements(float height)
        {
            List<(UIElementData Element, int Depth)> shown = new();
            void Add(UIElementData element, int depth)
            {
                shown.Add((element, depth));
                if (!_closed.Contains(element.Id))
                    foreach (UIElementData child in element.Children)
                        Add(child, depth + 1);
            }
            if (_reveal && Active is { } revealed)
            {
                for (UIElementData? up = Document.ParentOf(revealed); up is not null; up = Document.ParentOf(up))
                    _closed.Remove(up.Id);
                _reveal = false;
            }
            Add(Document.Root, 0);
            Gui.CardBadge(Document.Elements.Count().ToString(), Style.Color(StyleColor.TextDim), "Elements in this document");
            using CardScope card = Gui.Card("##ui_elements", "Elements", Icon.Hierarchy, null, UILook.LayoutColor);
            _tree.Draw(shown.Select(e =>
            {
                UIElementData element = e.Element;
                HashSet<string> slots = SlotsOf(element);
                string[] missing = slots.Where(s => Document.Slot(s) is null).ToArray();
                bool hidden = _hidden.Contains(element.Id);
                string detail = missing.Length > 0 ? "! " + missing[0] : slots.Count > 0 ? string.Join(", ", slots) : element.Name.Length > 0 && element.Name != UILook.NameOf(element.Type) ? UILook.NameOf(element.Type) : string.Empty;
                return new Row(element.Title, UILook.IconOf(element.Type), UILook.ColorOf(element.Type), detail, _selected.Contains(element.Id), hidden,
                    missing.Length > 0 ? ChoreoGraphEditorPanel.IssueColor : slots.Count > 0 ? UILook.Slot : null,
                    missing.Length > 0 ? $"There is no slot {missing[0]}" : slots.Count > 0 ? $"Uses {string.Join(", ", slots)}" : null,
                    e.Depth, element.Children.Count > 0, !_closed.Contains(element.Id), 0.0f, hidden ? Icon.EyeOff : Icon.Eye, hidden, hidden ? "Show it here again" : "Hide it here. The game still shows it");
            }).ToList(), 18, height);

            if (_tree.Toggled >= 0 && !_closed.Remove(shown[_tree.Toggled].Element.Id))
                _closed.Add(shown[_tree.Toggled].Element.Id);
            if (_tree.TailClicked >= 0)
            {
                string id = shown[_tree.TailClicked].Element.Id;
                if (!_hidden.Remove(id))
                    _hidden.Add(id);
                _shownVersion = -1;
            }
            int picked = Math.Max(_tree.Clicked, _tree.IconClicked);
            if (picked >= 0)
            {
                if ((Gui.KeyModifiers & (KeyModifiers.Ctrl | KeyModifiers.Shift)) != 0)
                    ToggleSelected(shown[picked].Element);
                else
                    Select(shown[picked].Element);
            }
            if (_tree.DoubleClicked >= 0)
                RenameElement(shown[_tree.DoubleClicked].Element);
            if (_tree.RightClicked >= 0)
            {
                if (!_selected.Contains(shown[_tree.RightClicked].Element.Id))
                    Select(shown[_tree.RightClicked].Element);
                OpenElementMenu();
            }
            if (_tree.Dragged >= 0 && !ReferenceEquals(shown[_tree.Dragged].Element, Document.Root))
            {
                if (!_selected.Contains(shown[_tree.Dragged].Element.Id))
                    Select(shown[_tree.Dragged].Element);
                List<UIElementData> moved = Movable();
                DragPayload.Begin("ui_designer", new object[] { new ElementDrag(moved.Select(e => e.Id).ToArray()) }, moved.Count == 1 ? moved[0].Title : $"{moved.Count} elements", UILook.IconOf(moved[0].Type), UILook.ColorOf(moved[0].Type));
                _draggingPalette = true;
            }
            TreeDrop(shown);
        }

        private void TreeDrop(List<(UIElementData Element, int Depth)> shown)
        {
            _tree.Marker = (-1, 0);
            if (_tree.Over < 0 || _tree.Over >= shown.Count || !TakesDrag())
                return;
            UIElementData over = shown[_tree.Over].Element;
            bool holds = UICatalog.HoldsChildren(over.Type), root = ReferenceEquals(over, Document.Root);
            int side = root || holds && _tree.OverAt is > 0.28f and < 0.72f ? 0 : _tree.OverAt < 0.5f ? -1 : 1;
            UIElementData? parent = side == 0 ? over : Document.ParentOf(over);
            if (parent is null)
                return;
            int index = side == 0 ? -1 : parent.Children.IndexOf(over) + (side > 0 ? 1 : 0);
            string? refused = Dragged().Select(e => UIEdit.CanAdd(Document, parent, e)).FirstOrDefault(r => r is not null) ?? UIEdit.CanAdd(Document, parent);
            _tree.Marker = (_tree.Over, side);
            DragPayload.Hover(this, refused ?? $"Into {parent.Title}", refused is null);
            if (DragPayload.IsDropping && refused is null)
                Drop(parent, index, null);
        }

        private static bool TakesDrag() => DragPayload.Items is { Length: > 0 } items
            && (items[0] is PaletteDrag or ElementDrag || DragPayload.Asset is { } asset && (UIAssetFiles.IsDocument(asset.Path) || AssetIndex.KindOf(Path.GetExtension(asset.Path).TrimStart('.')) == AssetKind.Image));

        private IEnumerable<UIElementData> Dragged() =>
            DragPayload.Items is [ElementDrag drag] ? drag.Ids.Select(id => Document.Find(id)).OfType<UIElementData>() : Array.Empty<UIElementData>();

        // at: the place in a Canvas, in UI pixels.
        private void Drop(UIElementData parent, int index, Vector2? at)
        {
            object[]? items = DragPayload.Take();
            _draggingPalette = false;
            if (items is [PaletteDrag palette])
                AddElement(palette.Type, parent, index, at);
            else if (items is [ElementDrag drag])
                MoveInto(drag.Ids.Select(id => Document.Find(id)).OfType<UIElementData>().ToList(), parent, index);
            else if (items is [AssetRef asset] && ProjectService.Assets?.GuidOf(asset.Path) is { } guid)
            {
                if (UIAssetFiles.IsDocument(asset.Path))
                    AddElement(UIElementType.Document, parent, index, at, e => e.Document = guid);
                else
                    AddElement(UIElementType.Image, parent, index, at, e => e.Values[UICatalog.Get(UIProperty.Image).Name] = guid);
            }
        }

        // index counts all children of parent, the moved ones included.
        private void MoveInto(List<UIElementData> elements, UIElementData parent, int index)
        {
            if (elements.Count == 0)
                return;
            Do(elements.Count == 1 ? $"Move {elements[0].Title}" : $"Move {elements.Count} Elements", () =>
            {
                UIElementData? before = index < 0 ? null : parent.Children.Skip(index).FirstOrDefault(c => !elements.Contains(c));
                string? refused = null;
                foreach (UIElementData element in elements)
                    refused = UIEdit.Move(Document, element, parent, before is null ? -1 : IndexWithout(parent, element, before)) ?? refused;
                return refused;
            });
        }

        private static int IndexWithout(UIElementData parent, UIElementData moved, UIElementData before)
        {
            int at = parent.Children.IndexOf(before), own = parent.Children.IndexOf(moved);
            return own >= 0 && own < at ? at - 1 : at;
        }

        // ------------------------------------------------------------
        // Slots
        // ------------------------------------------------------------

        private static string ShortType(string type)
        {
            string name = type.Split(',')[0];
            return name[(name.LastIndexOf('.') + 1)..];
        }

        // The components the document reads from or calls on a slot.
        private List<string> AskedOf(UISlotData slot)
        {
            HashSet<string> asked = new();
            void Add(UIPath? path)
            {
                if (path is not null && path.Slot == slot.Name && path.Members.Length > 1 && !slot.IsItem)
                    asked.Add(path.Members[0]);
            }
            foreach (UIElementData element in Document.Elements)
            {
                foreach (string text in element.Bindings.Values.Select(b => b.From).Concat(element.Events.Values))
                    Add(UIPath.TryParse(text, out UIPath? path) ? path : null);
                foreach (string property in new[] { nameof(UIProperty.Text), nameof(UIProperty.Placeholder) })
                    if (element.Values[property] is System.Text.Json.Nodes.JsonValue value && value.TryGetValue(out string? text))
                        foreach (UITemplate.Part part in UITemplate.Parse(text).Parts)
                            Add(part.Path);
            }
            return asked.OrderBy(a => a, StringComparer.Ordinal).ToList();
        }

        private void DrawSlots()
        {
            Gui.CardAction(Icon.Plus, "Add a slot: an actor or an item this document gets its values from");
            using CardScope card = Gui.Card("##ui_slots", "Slots", Icon.Actor, null, UILook.Slot);
            if (Gui.TakeCardAction())
                PromptSlot();
            foreach (UISlotData slot in Document.Slots)
            {
                using (Gui.Id(slot.Id))
                {
                    ActorID actor = _previewed.GetValueOrDefault(slot.Id);
                    string name = actor.Value != 0 ? ActorTree.GetName(actor) : string.Empty;
                    string chip = slot.IsItem ? "Item" : slot.Type.Length > 0 ? ShortType(slot.Type) : string.Empty;
                    Result row = Gui.PickerField(slot.Name, slot.IsItem ? "an item of a list" : name.Length > 0 ? name : "Own values", slot.IsItem ? Icon.UIList : Icon.Actor,
                        name.Length > 0 ? UILook.Slot : Style.Color(StyleColor.TextDim), chip: chip.Length > 0 ? chip : null);
                    Rect rect = Gui.ItemRect;
                    Gui.Tooltip((slot.Description.Length > 0 ? slot.Description + "\n" : string.Empty)
                        + (slot.IsItem ? "The document is used for the items of a List" : "The actor of the open scenes its values are shown with here. Own values: the Preview values of the elements") + "\nRight-click for more");
                    if (row.Clicked() && !slot.IsItem)
                    {
                        _pickingSlot = slot.Id;
                        _slotPopupAt = new Vector2(rect.min.x, rect.max.y + 2.0f);
                    }
                    if ((row & Result.RightClicked) != 0)
                        SlotMenu(slot, new Vector2(rect.min.x, rect.max.y + 2.0f));
                }
                if (AskedOf(slot) is { Count: > 0 } asked)
                    ChoreoFields.Wrapped("##asks" + slot.Id, "asks for: " + string.Join(", ", asked), Style.Color(StyleColor.TextDim), 6.0f);
            }
            if (_pickingSlot.Length > 0 && Document.Slots.Find(s => s.Id == _pickingSlot) is { } picking)
            {
                if (!_actorPicker.IsOpen && !_pickerOpened)
                {
                    _pickerOpened = true;
                    Type? type = picking.Type.Length > 0 ? ComponentCatalog.Types.FirstOrDefault(t => t.Key == picking.Type)?.Type : null;
                    _actorPicker.Open(PreviewPopup, type, ActorID.InvalidID);
                }
                if (_actorPicker.Draw(PreviewPopup, _slotPopupAt, _previewed.GetValueOrDefault(picking.Id), false) is { } picked)
                {
                    if (picked.Actor.Value != 0)
                        _previewed[picking.Id] = picked.Actor;
                    else
                        _previewed.Remove(picking.Id);
                    _shownVersion = -1;
                }
                if (!_actorPicker.IsOpen)
                    (_pickingSlot, _pickerOpened) = (string.Empty, false);
            }
            if (_typingSlot.Length > 0 && Document.Slots.Find(s => s.Id == _typingSlot) is { } typed)
            {
                if (!_slotType.IsOpen && !_pickerOpened)
                {
                    _pickerOpened = true;
                    _slotType.Open(true);
                }
                if (_slotType.DrawKey(_slotPopupAt, typed.Type.Length > 0 ? typed.Type : ComponentPicker.AnyActor) is { } key)
                    Do($"Change the Type of {typed.Name}", () => typed.Type = key == ComponentPicker.AnyActor ? string.Empty : key);
                if (!_slotType.IsOpen)
                    (_typingSlot, _pickerOpened) = (string.Empty, false);
            }
        }

        private bool _pickerOpened;

        private void PromptSlot() => CreateDialog.Open(new CreateRequest
        {
            Title = "Create Slot",
            Context = $"in {Driver!.Name}",
            Name = UIEdit.FreeSlot(Document, "Player"),
            DrawPreview = (draw, rect) => draw.Icon(Icon.Actor, rect.Center, 28.0f, UILook.Slot),
            Validate = name => UIEdit.SlotNameError(Document, name.Trim()) is { } wrong ? char.ToUpperInvariant(wrong[0]) + wrong[1..] : null,
            Commit = name =>
            {
                Do($"Add Slot {name.Trim()}", () => { UIEdit.AddSlot(Document, name.Trim()); });
                return null;
            },
        });

        private void SlotMenu(UISlotData slot, Vector2 at)
        {
            int uses = UIEdit.UsesOf(Document, slot);
            OpenMenu("ui.slot", new ContextMenuTarget(Icon.Actor, slot.Name, uses == 1 ? "used once" : $"used {uses} times", UILook.Slot), menu =>
            {
                menu.Item("Rename...", Icon.Font, () => RenameSlot(slot), enabled: !slot.IsSelf, tooltip: slot.IsSelf ? "Self is always the actor of the UI Document component" : "Everything here that uses it follows");
                menu.Item("Set Type...", Icon.Component, () => (_typingSlot, _slotPopupAt) = (slot.Id, at), tooltip: "The component an actor needs to go in this slot, or the class of an item");
                menu.Toggle("Required", Icon.Warning, slot.Required, on => Do("Change Required", () => slot.Required = on), !slot.IsSelf && !slot.IsItem, "An empty slot is reported");
                menu.Toggle("Item of a List", Icon.UIList, slot.IsItem, on => Do("Change Slot Kind", () => slot.Kind = on ? UISlotData.ItemKind : UISlotData.ActorKind), !slot.IsSelf, "The document is repeated by a List, once per item");
                menu.Separator();
                menu.List("Used By", Document.Elements.Where(e => SlotsOf(e).Contains(slot.Name)).Select(e => new ContextMenu.ListItem(e.Title, UILook.IconOf(e.Type), () => Select(e), IconColor: UILook.ColorOf(e.Type))).ToList());
                menu.Separator();
                menu.Item("Remove Slot", Icon.Trash, () => RemoveSlot(slot, uses), enabled: !slot.IsSelf);
            });
        }

        private void RenameSlot(UISlotData slot) => RenameDialog.Open(new RenameRequest
        {
            Title = "Rename Slot",
            Context = $"in {Driver!.Name}",
            Name = slot.Name,
            DrawPreview = (draw, rect) => draw.Icon(Icon.Actor, rect.Center, 28.0f, UILook.Slot),
            Validate = name => UIEdit.SlotNameError(Document, name.Trim(), slot) is { } wrong ? char.ToUpperInvariant(wrong[0]) + wrong[1..] : null,
            Commit = name =>
            {
                Do($"Rename Slot {slot.Name}", () => UIEdit.RenameSlot(Document, slot, name));
                return null;
            },
        });

        private void RemoveSlot(UISlotData slot, int uses)
        {
            void Remove() => Do($"Remove Slot {slot.Name}", () => UIEdit.RemoveSlot(Document, slot));
            if (uses == 0)
            {
                Remove();
                return;
            }
            ConfirmDialog.Open(new ConfirmRequest
            {
                Title = $"Remove Slot {slot.Name}",
                Message = uses == 1 ? "One place uses it and would be missing its value." : $"{uses} places use it and would be missing their values.",
                Detail = string.Join("\n", Document.Elements.Where(e => SlotsOf(e).Contains(slot.Name)).Take(8).Select(e => e.Title)),
                YesLabel = "Remove",
                NoLabel = "Cancel",
                DrawPreview = (draw, rect) => draw.Icon(Icon.Warning, rect.Center, 28.0f, Style.Color(StyleColor.IconWarning)),
                Confirm = Remove,
            });
        }
    }
}
