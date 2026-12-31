// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    public enum HierarchyDropPlace
    {
        Before,
        Into,
        After,
    }

    // Hierarchy row drag and drop: a press on an actor or group row that moves 5 px starts a drag of that row, or of the
    // whole selection when the row is selected. The drop spot follows the mouse: the top quarter of a row places the items
    // before it, the bottom quarter after it, the middle inside it (an actor or a group; a scene header = its root).
    public sealed partial class HierarchyPanel
    {
        private const float DragThreshold = 5.0f;

        private sealed class RowDrag
        {
            public required object Pressed;
            public Vector2 Start;
            public bool Moving;
            public List<object> Items = new();
            public EditorScene? Scene;
            public int TargetRow = -1;
            public HierarchyDropPlace Place;
            public string? Refused;
            // Test hook: shown without the mouse for this many more frames.
            public int HoldFrames = -1;
        }

        private RowDrag? _drag;

        // A Navigator asset dragged over the rows: the row under the mouse and the place, what a release would do there
        // (or why it's refused), and whether a material preview is showing on that row's actor.
        private sealed class AssetRowDrop
        {
            public int TargetRow = -1;
            public HierarchyDropPlace Place;
            public string Text = string.Empty;
            public bool Valid;
            public bool MaterialShown;
        }

        private readonly AssetRowDrop _assetDrop = new();
        // A plain click selects its row on release, unless it became a drag: dragging a row keeps the selection (and the
        // Inspector showing it), so the row can be dropped on the Inspector's reference fields.
        private object? _pendingPlain;
        // The mouse is over this panel and nothing covers it, so its rows take drops.
        private bool _mouseOver;
        private static (string Items, HierarchyDropPlace Place, string Target)? _hookDrag;

        // Called from a row's input with the press, in row space.
        private void PressRow(object item, Vector2 rowMouse, float left, int index)
        {
            if (_drag is null && Gui.MouseDown(0))
                _drag = new RowDrag { Pressed = item, Start = ToList(rowMouse, left, index) };
            else
                ApplyPendingPlain();
        }

        private void ApplyPendingPlain()
        {
            if (_pendingPlain is { } plain)
            {
                Selection.Set(plain);
                _selected = Selection.ActiveActor;
            }
            _pendingPlain = null;
        }

        private static Vector2 ToList(Vector2 rowMouse, float left, int index) => new(rowMouse.x - left, rowMouse.y + index * RowHeight);

        // Per visible row while drawing: follows the mouse (in list space) and draws the drop mark on the target row.
        private void TrackDrag(Painter draw, int index, float left)
        {
            TrackAssetDrop(draw, index, left);
            if (_drag is not RowDrag drag)
                return;
            if (drag.HoldFrames < 0)
            {
                Vector2 mouse = ToList(Gui.MousePosition, left, index);
                if (!drag.Moving)
                {
                    Vector2 delta = mouse - drag.Start;
                    if (MathF.Abs(delta.x) + MathF.Abs(delta.y) < DragThreshold)
                        return;
                    BeginDrag(drag);
                }
                int row = _mouseOver && mouse.y >= 0.0f && mouse.x >= 0.0f && mouse.x < _listWidth ? (int)MathF.Floor(mouse.y / RowHeight) : -1;
                drag.TargetRow = row >= _list.First && row < _list.Last && row < _rows.Count ? row : -1;
                if (drag.TargetRow >= 0)
                {
                    float within = mouse.y - drag.TargetRow * RowHeight;
                    drag.Place = _rows[drag.TargetRow].Kind == RowKind.Scene ? HierarchyDropPlace.Into
                        : within < RowHeight * 0.25f ? HierarchyDropPlace.Before
                        : within > RowHeight * 0.75f ? HierarchyDropPlace.After
                        : HierarchyDropPlace.Into;
                }
                drag.Refused = drag.TargetRow >= 0 ? Check(drag, TargetOf(_rows[drag.TargetRow])) : "Drop on a row";
            }
            if (index != drag.TargetRow)
                return;
            Color32 color = drag.Refused is null ? HierarchyStyle.DropValid : HierarchyStyle.DropRefused;
            float width = _listWidth;
            switch (drag.Place)
            {
                case HierarchyDropPlace.Before:
                    draw.RectFilled(Rect.FromXYWH(left + (_rows[index].Depth + 1) * TreeIndent, 0.0f, width, 2.0f), color);
                    break;
                case HierarchyDropPlace.After:
                    draw.RectFilled(Rect.FromXYWH(left + (_rows[index].Depth + 1) * TreeIndent, RowHeight - 2.0f, width, 2.0f), color);
                    break;
                default:
                    draw.RectFilled(Rect.FromXYWH(left, 0.0f, width, RowHeight), new Color32(color.r, color.g, color.b, 40));
                    draw.Rect(Rect.FromXYWH(left + 0.5f, 0.5f, width - 1.0f, RowHeight - 1.0f), color, 2.0f);
                    break;
            }
        }

        // Fixes the payload once the press becomes a drag.
        private void BeginDrag(RowDrag drag)
        {
            drag.Moving = true;
            _pendingPlain = null;
            IEnumerable<object> picked = Selection.Contains(drag.Pressed) ? Selection.Objects : new[] { drag.Pressed };
            (drag.Scene, drag.Items) = Payload(picked, drag.Pressed);
            bool group = drag.Items.Count == 1 && drag.Items[0] is SceneGroup;
            DragPayload.Begin("hierarchy", drag.Items.ToArray(), LabelOf(drag), group ? Icon.Group : Icon.Actor,
                group ? HierarchyStyle.GroupIcon : Style.Color(StyleColor.Text), betweenPanels: true);
        }

        // The items to move: actors and groups of the pressed item's scene, without those inside another dragged item.
        internal static (EditorScene? Scene, List<object> Items) Payload(IEnumerable<object> picked, object pressed)
        {
            EditorScene? scene = pressed switch
            {
                ActorID actor => SceneManager.SceneOf(actor),
                GroupRef group => SceneManager.Resolve(group)?.Scene,
                _ => null,
            };
            List<object> items = new();
            if (scene is null)
                return (null, items);
            foreach (object item in picked)
                if (item is ActorID actor && scene.Contains(actor))
                    items.Add(actor);
                else if (item is GroupRef group && SceneManager.Resolve(group) is { } resolved && resolved.Scene == scene)
                    items.Add(resolved.Group);
            items.RemoveAll(item => items.Any(other => !ReferenceEquals(other, item) && !Equals(other, item) && Inside(scene, item, other)));
            return (scene, items);
        }

        // Whether item sits inside other (an actor under it, or anything in its groups).
        private static bool Inside(EditorScene scene, object item, object other)
        {
            for (int guard = 0; guard < 4096; guard++)
            {
                (ulong owner, string group) = SceneManager.ContainerOf(scene, item);
                if (other is SceneGroup otherGroup && group.Length > 0 && scene.IsInGroup(group, otherGroup.Id))
                    return true;
                if (owner == 0)
                    return false;
                if (other is ActorID otherActor && otherActor.Value == owner)
                    return true;
                item = new ActorID(owner);
            }
            return false;
        }

        private static object? TargetOf(Row row) => row.Kind switch
        {
            RowKind.Actor => new ActorID(row.Id),
            RowKind.Group => row.Group,
            RowKind.Ghost => null,
            _ => row.Scene,
        };

        // Why the drop can't happen (null = it can).
        private static string? Check(RowDrag drag, object? target)
        {
            if (drag.Scene is not EditorScene scene || drag.Items.Count == 0)
                return "Only scene actors and groups move here";
            return CheckDrop(scene, drag.Items, target, drag.Place);
        }

        public static string? CheckDrop(EditorScene scene, IReadOnlyList<object> items, object? target, HierarchyDropPlace place)
        {
            if (PlayMode.IsActive)
                return "Stop play mode first";
            EditorScene? targetScene = target switch
            {
                EditorScene s => s,
                ActorID a => SceneManager.SceneOf(a),
                SceneGroup g => SceneManager.Scenes.FirstOrDefault(s => s.Groups.Contains(g)),
                _ => null,
            };
            if (targetScene != scene)
                return targetScene is null ? "Only scene actors and groups take items" : "Items can't move to another scene";
            if (items.Any(i => Equals(i, target) || ReferenceEquals(i, target)))
                return "That's one of the dragged items";
            foreach (object item in items)
                if (SceneManager.MoveBlockedReason(scene, item) is string why)
                    return why;
            if (target is not null && target is not EditorScene && items.Any(i => Inside(scene, target, i)))
                return "Items can't go inside themselves";
            if (place != HierarchyDropPlace.Into)
                target = target is EditorScene ? null : Container(scene, target!);
            return target switch
            {
                ActorID actor when ArchetypeDriver.IsCompositionActor(actor) => "Composition Actors don't take children here",
                ActorID actor when ActorEditorState.IsLockedInHierarchy(actor) => $"{ActorTree.GetName(actor)} is locked",
                SceneGroup group when SceneManager.IsGroupLocked(scene, group.Id) => $"{group.Name} is locked",
                _ => null,
            };
        }

        // The container a before/after drop lands in: the group, else the owner actor, else the scene.
        private static object Container(EditorScene scene, object target)
        {
            (ulong owner, string group) = SceneManager.ContainerOf(scene, target);
            if (scene.FindGroup(group) is { } g)
                return g;
            return owner != 0 ? new ActorID(owner) : scene;
        }

        // Moves items to the drop spot; logs and returns how many moved.
        public static int Drop(EditorScene scene, IReadOnlyList<object> items, object target, HierarchyDropPlace place)
        {
            string targetName = target switch
            {
                ActorID actor => ActorTree.GetName(actor),
                SceneGroup group => group.Name,
                EditorScene s => s.Name,
                _ => "?",
            };
            string where = $"{place.ToString().ToLowerInvariant()} {targetName}";
            if (CheckDrop(scene, items, target, place) is string refused)
            {
                Debug.Log($"[Debug] Hierarchy move of {items.Count} item(s) {where} refused: {refused}");
                return 0;
            }
            (int moved, string? why) = place == HierarchyDropPlace.Into
                ? target switch
                {
                    ActorID actor => SceneManager.MoveItems(scene, items, actor.Value, string.Empty, null, false),
                    SceneGroup group => SceneManager.MoveItems(scene, items, 0, group.Id, null, false),
                    _ => SceneManager.MoveItems(scene, items, 0, string.Empty, null, false),
                }
                : MoveBeside(scene, items, target, place == HierarchyDropPlace.After);
            Debug.Log($"[Debug] Hierarchy moved {moved} item(s) {where}{(why is null ? string.Empty : $" ({why})")}");
            return moved;
        }

        private static (int, string?) MoveBeside(EditorScene scene, IReadOnlyList<object> items, object target, bool after)
        {
            (ulong owner, string group) = SceneManager.ContainerOf(scene, target);
            return SceneManager.MoveItems(scene, items, owner, group, target, after);
        }

        // Before the rows: drops on release, or selects when the press ends without a drag. The shell cancels and releases
        // the payload (DragPayload.UpdateMouse); a drag that ended while this panel was folded or hidden is forgotten.
        private void UpdateDrag()
        {
            _mouseOver = Gui.IsMouseOverArea;
            if (_hookDrag is { } hook)
            {
                _hookDrag = null;
                StartHookDrag(hook.Items, hook.Place, hook.Target);
            }
            if (_drag is not RowDrag drag)
                return;
            if (drag.HoldFrames >= 0)
            {
                if (drag.HoldFrames-- == 0)
                    _drag = null;
                return;
            }
            if (drag.Moving ? DragPayload.Items is null || DragPayload.Source != "hierarchy" : Gui.KeyPressed(Key.Escape, false))
            {
                _drag = null;
                return;
            }
            if (Gui.MouseDown(0))
                return;
            _drag = null;
            if (!drag.Moving)
            {
                ApplyPendingPlain();
                return;
            }
            if (drag.TargetRow < 0 || !_mouseOver)
                return;
            DragPayload.Cancel();
            if (drag.Scene is { } scene && drag.TargetRow < _rows.Count && drag.Refused is null && TargetOf(_rows[drag.TargetRow]) is { } target)
                Drop(scene, drag.Items, target, drag.Place);
        }

        private static bool AssetDragActive(out AssetRef asset)
        {
            asset = default;
            if ((!DragPayload.IsDragging && !DragPayload.IsDropping) || DragPayload.Source == "hierarchy" || DragPayload.Asset is not { } dragged)
                return false;
            asset = dragged;
            return AssetPlacement.KindOf(asset.Path) != AssetDropKind.None && (DragPayload.TestTarget is null || DragPayload.TestTarget == "hierarchy");
        }

        // Per visible row: finds the row under the mouse for an asset drag and draws its drop mark.
        private void TrackAssetDrop(Painter draw, int index, float left)
        {
            if (!AssetDragActive(out AssetRef asset))
                return;
            if (index == _list.First)
            {
                if (AssetDropTest.HierarchyTarget is { } test)
                {
                    _assetDrop.TargetRow = _rows.FindIndex(r => RowName(r) == test.Row);
                    _assetDrop.Place = test.Place switch { "before" => HierarchyDropPlace.Before, "after" => HierarchyDropPlace.After, _ => HierarchyDropPlace.Into };
                }
                else
                {
                    Vector2 mouse = ToList(Gui.MousePosition, left, index);
                    int row = _mouseOver && mouse.y >= 0.0f && mouse.x >= 0.0f && mouse.x < _listWidth ? (int)MathF.Floor(mouse.y / RowHeight) : -1;
                    _assetDrop.TargetRow = row >= _list.First && row < _list.Last && row < _rows.Count ? row : -1;
                    if (_assetDrop.TargetRow >= 0)
                    {
                        float within = mouse.y - _assetDrop.TargetRow * RowHeight;
                        _assetDrop.Place = _rows[_assetDrop.TargetRow].Kind == RowKind.Scene ? HierarchyDropPlace.Into
                            : within < RowHeight * 0.25f ? HierarchyDropPlace.Before
                            : within > RowHeight * 0.75f ? HierarchyDropPlace.After
                            : HierarchyDropPlace.Into;
                    }
                }
                if (_assetDrop.TargetRow >= 0)
                {
                    string? refused = CheckAssetDrop(asset, _rows[_assetDrop.TargetRow], _assetDrop.Place, out _, out string text);
                    (_assetDrop.Valid, _assetDrop.Text) = (refused is null, refused ?? text);
                }
            }
            if (index != _assetDrop.TargetRow)
                return;
            Color32 color = _assetDrop.Valid ? HierarchyStyle.DropValid : HierarchyStyle.DropRefused;
            switch (_assetDrop.Place)
            {
                case HierarchyDropPlace.Before:
                    draw.RectFilled(Rect.FromXYWH(left + (_rows[index].Depth + 1) * TreeIndent, 0.0f, _listWidth, 2.0f), color);
                    break;
                case HierarchyDropPlace.After:
                    draw.RectFilled(Rect.FromXYWH(left + (_rows[index].Depth + 1) * TreeIndent, RowHeight - 2.0f, _listWidth, 2.0f), color);
                    break;
                default:
                    draw.RectFilled(Rect.FromXYWH(left, 0.0f, _listWidth, RowHeight), new Color32(color.r, color.g, color.b, 40));
                    draw.Rect(Rect.FromXYWH(left + 0.5f, 0.5f, _listWidth - 1.0f, RowHeight - 1.0f), color, 2.0f);
                    break;
            }
        }

        private static string RowName(Row row) => row.Kind switch
        {
            RowKind.Actor => ActorTree.GetName(new ActorID(row.Id)),
            RowKind.Group => row.Group!.Name,
            RowKind.Scene => row.Scene?.Name ?? string.Empty,
            _ => string.Empty,
        };

        // After the rows: claims the hover, keeps the material preview on the target actor, drops on release.
        private void UpdateAssetDrop()
        {
            bool active = AssetDragActive(out AssetRef asset);
            int target = active && _assetDrop.TargetRow < _rows.Count ? _assetDrop.TargetRow : -1;
            bool material = active && AssetPlacement.KindOf(asset.Path) == AssetDropKind.Material;
            if (_assetDrop.MaterialShown && (!material || target < 0 || !_assetDrop.Valid || _rows[target].Kind != RowKind.Actor))
            {
                MaterialDropPreview.Restore();
                _assetDrop.MaterialShown = false;
            }
            if (target < 0)
            {
                _assetDrop.TargetRow = -1;
                return;
            }
            Row row = _rows[target];
            if (material && _assetDrop.Valid && AssetPlacement.GuidOf(asset.Path) is string guid)
            {
                MaterialDropPreview.Show(new ActorID(row.Id), null, guid);
                _assetDrop.MaterialShown = true;
            }
            DragPayload.Hover(this, _assetDrop.Text, _assetDrop.Valid);
            if (!DragPayload.IsDropping)
                return;
            DragPayload.Take();
            _assetDrop.TargetRow = -1;
            string where = $"{_assetDrop.Place.ToString().ToLowerInvariant()} {RowName(row)}";
            if (!_assetDrop.Valid)
            {
                Debug.Log($"[Debug] Hierarchy drop of {asset.DisplayName} {where} refused: {_assetDrop.Text}");
                return;
            }
            if (material)
            {
                MaterialDropPreview.Commit();
                _assetDrop.MaterialShown = false;
                Debug.Log($"[Debug] Hierarchy material {asset.DisplayName} on {RowName(row)} (all)");
                return;
            }
            DropAsset(asset, row, _assetDrop.Place);
        }

        // Why the asset can't go there (null = it can), where it would go and what the ghost says.
        private static string? CheckAssetDrop(AssetRef asset, Row row, HierarchyDropPlace place, out ActorPlace where, out string text)
        {
            where = default;
            text = string.Empty;
            if (PlayMode.IsActive)
                return "Stop play mode first";
            object? target = TargetOf(row);
            if (AssetPlacement.KindOf(asset.Path) == AssetDropKind.Material)
            {
                if (target is not ActorID actor || place != HierarchyDropPlace.Into)
                    return "Drop a material onto a mesh actor's row";
                if (!ComponentData.Has<MeshRendererData>(actor))
                    return ArchetypeDriver.IsCompositionActor(actor) || ComponentData.Has<ArchetypeDriverData>(actor)
                        ? "Archetype parts take materials in the Archetype Editor" : $"{ActorTree.GetName(actor)} has no Mesh Renderer";
                if (ActorEditorState.IsLockedInHierarchy(actor))
                    return $"{ActorTree.GetName(actor)} is locked";
                if (AssetPlacement.GuidOf(asset.Path) is null)
                    return $"{asset.DisplayName} isn't imported yet";
                text = $"Material -> {ActorTree.GetName(actor)} (all)";
                return null;
            }
            switch (target)
            {
                case ActorID actor when ArchetypeDriver.IsCompositionActor(actor):
                    return "Composition Actors don't take children here";
                case ActorID actor when SceneManager.SceneOf(actor) is null:
                    return $"{ActorTree.GetName(actor)} isn't a scene actor";
                case ActorID actor:
                    where = place == HierarchyDropPlace.Into ? ActorPlace.Under(actor) : ActorPlace.Beside(actor);
                    break;
                case SceneGroup group when SceneManager.Scenes.FirstOrDefault(s => s.Groups.Contains(group)) is { } scene:
                    where = place == HierarchyDropPlace.Into ? ActorPlace.In(scene, group) : ActorPlace.Beside(scene, group);
                    break;
                case EditorScene scene:
                    where = ActorPlace.Root(scene);
                    break;
                default:
                    return "Drop on a scene, a group or an actor";
            }
            if (AssetPlacement.BlockedReason(asset.Path, where) is string why)
                return why;
            text = place == HierarchyDropPlace.Into ? $"Place in {where.Path}" : $"Place {place.ToString().ToLowerInvariant()} {RowName(row)}";
            return null;
        }

        private static void DropAsset(AssetRef asset, Row row, HierarchyDropPlace place)
        {
            if (CheckAssetDrop(asset, row, place, out ActorPlace where, out _) is string refused)
            {
                Debug.Log($"[Debug] Hierarchy drop of {asset.DisplayName} refused: {refused}");
                return;
            }
            Actor? created = AssetPlacement.Create(asset.Path, where);
            if (created is null)
                return;
            object? target = TargetOf(row);
            if (place != HierarchyDropPlace.Into && target is not null && SceneManager.SceneOf(created.ID) is { } scene)
                MoveBeside(scene, new object[] { created.ID }, target, place == HierarchyDropPlace.After);
            Selection.Set(created.ID);
            Debug.Log($"[Debug] Hierarchy placed {asset.DisplayName} {place.ToString().ToLowerInvariant()} {RowName(row)} as {ActorTree.GetName(created.ID)}");
        }

        private static string LabelOf(RowDrag drag) => drag.Items.Count == 1 ? drag.Items[0] switch
        {
            ActorID actor => ActorTree.GetName(actor),
            SceneGroup group => group.Name,
            _ => "1 item",
        } : $"{drag.Items.Count} items";

        // The ghost under the mouse while dragging over this panel (the shell's chip shows elsewhere): the item count and, when refused, why.
        private void DrawDragGhost()
        {
            if (_drag is not { Moving: true } drag || (drag.HoldFrames < 0 && !_mouseOver))
                return;
            string label = LabelOf(drag);
            if (drag.HoldFrames < 0)
                DragPayload.Hover(this, drag.Refused ?? label, drag.Refused is null);
            string text = drag.Refused is null ? label : $"{label}: {drag.Refused}";
            Vector2 size = new(Gui.MeasureText(text).x + 34.0f, 22.0f);
            Vector2 at = drag.HoldFrames >= 0 && drag.TargetRow >= 0 ? new Vector2(40.0f, (drag.TargetRow + 1) * RowHeight + HeaderHeight) : Gui.MousePosition + new Vector2(14.0f, 10.0f);
            using var overlay = Gui.Overlay("hierarchy_drag", at, size);
            if (!overlay.IsOpen)
                return;
            using var canvas = Gui.Canvas("##ghost", size);
            Painter draw = canvas.Draw;
            Color32 edge = drag.Refused is null ? HierarchyStyle.DropValid : HierarchyStyle.DropRefused;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, size.x, size.y), new Color32(43, 43, 43, 235), 4.0f);
            draw.Rect(Rect.FromXYWH(0.5f, 0.5f, size.x - 1.0f, size.y - 1.0f), edge, 4.0f);
            draw.Icon(drag.Items.Count == 1 && drag.Items[0] is SceneGroup ? Icon.Group : Icon.Actor, new Vector2(14.0f, size.y * 0.5f), 12.0f,
                drag.Items.Count == 1 && drag.Items[0] is SceneGroup ? HierarchyStyle.GroupIcon : Style.Color(StyleColor.Text));
            draw.Text(new Vector2(26.0f, MathF.Round((size.y - Gui.MeasureText(text).y) * 0.5f)), drag.Refused is null ? Style.Color(StyleColor.Text) : HierarchyStyle.DropRefused, text);
        }

        // Hook verb dragshow: shows a drag of items (names joined by +) at a target row for 900 frames, without dropping.
        private void StartHookDrag(string names, HierarchyDropPlace place, string target)
        {
            List<object> picked = new();
            foreach (string name in names.Split('+'))
                if (FindActor(name) is { } actor)
                    picked.Add(actor);
                else if (FindGroup(name) is { } group)
                    picked.Add(SceneManager.RefOf(group.Scene, group.Group));
            int row = _rows.FindIndex(r => r.Kind switch
            {
                RowKind.Actor => ActorTree.GetName(new ActorID(r.Id)) == target,
                RowKind.Group => r.Group!.Name == target,
                _ => r.Scene?.Name == target,
            });
            if (picked.Count == 0 || row < 0)
            {
                Debug.Log($"[Debug] Hierarchy drag hook: no {(picked.Count == 0 ? names : target)}");
                return;
            }
            RowDrag drag = new() { Pressed = picked[0], Moving = true, TargetRow = row, Place = place, HoldFrames = 900 };
            (drag.Scene, drag.Items) = Payload(picked, picked[0]);
            drag.Refused = Check(drag, TargetOf(_rows[row]));
            _drag = drag;
            Debug.Log($"[Debug] Hierarchy drag shown: {drag.Items.Count} item(s) {place.ToString().ToLowerInvariant()} {target}, {drag.Refused ?? "valid"}");
        }

        // Hook verbs drag (drops at once) and dragshow (shows it): <a>[+<b>]=<into|before|after>:<target>.
        private static void DragHook(string arg, bool show)
        {
            if (arg.Split('=') is not [var names, var spot] || spot.Split(':', 2) is not [var placeText, var target]
                || !Enum.TryParse(placeText, true, out HierarchyDropPlace place))
            {
                Debug.Log($"[Debug] Hierarchy drag hook: bad spec {arg}");
                return;
            }
            if (show)
            {
                _hookDrag = (names, place, target);
                return;
            }
            List<object> picked = new();
            foreach (string name in names.Split('+'))
                if (FindActor(name) is { } actor)
                    picked.Add(actor);
                else if (FindGroup(name) is { } group)
                    picked.Add(SceneManager.RefOf(group.Scene, group.Group));
            object? targetItem = FindActor(target) is { } targetActor ? targetActor
                : FindGroup(target) is { } targetGroup ? targetGroup.Group
                : SceneManager.Scenes.FirstOrDefault(s => s.Name == target);
            (EditorScene? scene, List<object> items) = picked.Count > 0 ? Payload(picked, picked[0]) : (null, new List<object>());
            if (scene is null || targetItem is null)
            {
                Debug.Log($"[Debug] Hierarchy drag hook: no {(scene is null ? names : target)}");
                return;
            }
            Drop(scene, items, targetItem, place);
        }

        // Hook verb order:<actor, group or scene>: logs the items of that container in Hierarchy order.
        private static void OrderHook(string name)
        {
            (EditorScene Scene, ulong Owner, string Group)? container = FindActor(name) is { } actor && SceneManager.SceneOf(actor) is { } s ? (s, actor.Value, string.Empty)
                : FindGroup(name) is { } group ? (group.Scene, 0, group.Group.Id)
                : SceneManager.Scenes.FirstOrDefault(sc => sc.Name == name) is { } scene ? (scene, 0, string.Empty)
                : null;
            if (container is not { } c)
            {
                Debug.Log($"[Debug] Hierarchy order: no {name}");
                return;
            }
            IEnumerable<string> names = SceneManager.Siblings(c.Scene, c.Owner, c.Group).Select(i => i switch
            {
                ActorID a => ActorTree.GetName(a),
                SceneGroup g => $"[{g.Name}]",
                _ => "?",
            });
            Debug.Log($"[Debug] Hierarchy order of {name}: {string.Join(", ", names)}");
        }
    }
}
