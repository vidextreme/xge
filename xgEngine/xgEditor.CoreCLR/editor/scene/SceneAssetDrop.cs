// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // A Navigator asset dragged over a Scene view. A placeable (prefab, archetype, model) is created as a real actor at
    // the root of the active scene as soon as the mouse enters, then follows the surface under the mouse
    // (PlacementSurface): upright with its lowest point on the hit, or with Alt held turned so its up axis follows the
    // surface normal. A material shows on the submesh under the mouse (Shift: the whole actor). Leaving the view or
    // cancelling undoes the preview; releasing keeps it.
    internal static class SceneAssetDrop
    {
        private static readonly Color32 _ring = new(92, 200, 120, 230);

        private static object? _owner;
        private static string _path = string.Empty;
        private static ActorID _preview;
        private static HashSet<ulong> _previewTree = new();
        private static Quaternion _source = Quaternion.Identity;
        private static float _bottom;
        private static bool _alignedLast;
        private static PlacementHit? _hit;

        public static bool IsActive => _owner is not null;

        // Once a frame per Scene view, inside its GUI. Returns true while it owns the mouse (tools and picking skip).
        public static bool Update(object panel, SceneViewContext context)
        {
            if (!DragPayload.IsDragging && !DragPayload.IsDropping)
            {
                if (_owner == panel)
                    Cancel("cancelled");
                return false;
            }
            if (DragPayload.Asset is not { } asset || AssetPlacement.KindOf(asset.Path) == AssetDropKind.None
                || (DragPayload.TestTarget is { } target && target != "scene"))
                return false;
            Vector2? test = AssetDropTest.ScenePoint(context.ViewRect);
            Vector2 mouse = test ?? Gui.MousePosition;
            Rect rect = context.ViewRect;
            bool inside = (test is not null || Gui.IsMouseOver(rect)) && mouse.x >= rect.min.x && mouse.x < rect.max.x && mouse.y >= rect.min.y && mouse.y < rect.max.y;
            if (!inside)
            {
                if (_owner == panel)
                    Cancel("left the view");
                return false;
            }
            if (_owner is not null && _owner != panel)
                Cancel("moved to another view");
            _owner = panel;
            ViewRay ray = context.Projector(rect).RayAt(mouse);
            Vector3 origin = GizmoMath.V(ray.Origin);
            Vector3 direction = GizmoMath.V(ray.Direction);
            if (AssetPlacement.KindOf(asset.Path) == AssetDropKind.Material)
                UpdateMaterial(asset, origin, direction, context.FarZ);
            else
                UpdatePlaceable(asset, origin, direction, context.FarZ);
            return true;
        }

        // Inside the view's clip: the hit ring and normal tick, and the preview's box.
        public static void Draw(object panel, Painter draw, SceneViewContext context)
        {
            if (_owner != panel || _hit is not { } hit || _preview.Value == 0)
                return;
            GizmoPainter paint = new(draw, context.Projector(context.ViewRect));
            foreach (WorldBox box in new SceneQuery(new[] { _preview }).Boxes(_preview, true))
                paint.BoxOutline(box, GizmoPainter.Outline);
            ViewProjector view = context.Projector(context.ViewRect);
            if (!view.Project(GizmoMath.V(hit.Point), out Vector2 at))
                return;
            draw.Circle(at, 9.0f, _ring, 2.0f);
            draw.CircleFilled(at, 2.5f, _ring);
            float length = MathF.Max(view.WorldPerPixel(GizmoMath.V(hit.Point)) * 28.0f, 0.01f);
            if (view.Project(GizmoMath.V(hit.Point + hit.Normal * length), out Vector2 tip))
                draw.Line(at, tip, _ring, 2.0f);
        }

        private static void UpdatePlaceable(AssetRef asset, Vector3 origin, Vector3 direction, float far)
        {
            ActorPlace place = ActorPlace.Root(SceneManager.Active);
            if (_preview.Value == 0 || _path != asset.Path)
            {
                if (_preview.Value != 0)
                    DestroyPreview();
                if (AssetPlacement.BlockedReason(asset.Path, place) is string why)
                {
                    Refuse(why);
                    return;
                }
                SceneManager.HoldDirtyCheck = true;
                Actor? created = AssetPlacement.Create(asset.Path, place);
                if (created is null)
                {
                    SceneManager.HoldDirtyCheck = false;
                    Refuse($"{asset.DisplayName} couldn't be created");
                    return;
                }
                _preview = created.ID;
                _path = asset.Path;
                _source = Transform.Exists(_preview) ? Transform.Of(_preview).Rotation : Quaternion.Identity;
                _bottom = 0.0f;
                _alignedLast = false;
            }
            _previewTree = Tree(_preview);
            bool align = AssetDropTest.Alt ?? (Gui.KeyModifiers & KeyModifiers.Alt) != 0;
            PlacementHit hit = PlacementSurface.Find(origin, direction, far, a => _previewTree.Contains(a.Value));
            _hit = hit;
            if (!_alignedLast && Transform.Exists(_preview) && new SceneQuery(new[] { _preview }).TryGetBounds(_preview, true, out WorldBounds bounds))
                _bottom = Transform.Of(_preview).Position.y - bounds.Min.y;
            (Vector3 position, Quaternion rotation) = PlacementMath.RestOn(hit.Point, hit.Normal, _source, _bottom, align);
            if (Transform.Exists(_preview))
            {
                Transform transform = Transform.Of(_preview);
                TransformData world = transform.World;
                world.Position = position;
                world.Rotation = rotation;
                transform.World = world;
            }
            _alignedLast = align;
            DragPayload.Hover(_owner!, $"Place {hit.Describe()}{(align ? ", aligned" : string.Empty)}", true);
            if (!DragPayload.IsDropping)
                return;
            DragPayload.Take();
            ActorID placed = _preview;
            Finish();
            SceneManager.Touch(SceneManager.SceneOf(placed));
            Selection.Set(placed);
            Debug.Log($"[Drop] Placed {ActorTree.GetName(placed)} at {Format(position)} {hit.Describe()}{(align ? " aligned to the normal" : string.Empty)}");
        }

        private static void UpdateMaterial(AssetRef asset, Vector3 origin, Vector3 direction, float far)
        {
            if (DestroyPreviewIfAny())
                SceneManager.HoldDirtyCheck = false;
            string? guid = AssetPlacement.GuidOf(asset.Path);
            SubmeshTarget? target = guid is null ? null : SubmeshPick.At(origin, direction, far);
            string? refused = PlayMode.IsActive ? "Stop play mode first"
                : guid is null ? $"{asset.DisplayName} isn't imported yet"
                : EngineAssets.IsInternal(asset.Path) ? "Internal engine materials can't be assigned"
                : target is null ? "Drop on a mesh actor"
                : target.Value.Refused;
            if (refused is not null)
            {
                MaterialDropPreview.Restore();
                Refuse(refused);
                return;
            }
            SubmeshTarget hit = target!.Value;
            bool whole = (AssetDropTest.Shift ?? (Gui.KeyModifiers & KeyModifiers.Shift) != 0) || hit.Submesh is null;
            MaterialDropPreview.Show(hit.Actor, whole ? null : hit.Submesh, guid!);
            string where = whole ? $"{ActorTree.GetName(hit.Actor)} (all)" : $"{ActorTree.GetName(hit.Actor)} / {hit.SubmeshName}";
            DragPayload.Hover(_owner!, whole ? $"Material -> {where}" : $"Material -> {where}   Shift: all", true);
            if (!DragPayload.IsDropping)
                return;
            DragPayload.Take();
            MaterialDropPreview.Commit();
            Finish();
            Debug.Log($"[Drop] Material {asset.DisplayName} on {where}");
        }

        private static void Refuse(string why)
        {
            DragPayload.Hover(_owner!, why, false);
            if (!DragPayload.IsDropping)
                return;
            DragPayload.Take();
            Finish();
            Debug.Log($"[Drop] Refused: {why}");
        }

        private static void Cancel(string why)
        {
            bool had = _preview.Value != 0 || MaterialDropPreview.IsApplied;
            DestroyPreviewIfAny();
            MaterialDropPreview.Restore();
            Finish();
            if (had)
                Debug.Log($"[Drop] Preview removed: {why}");
        }

        private static bool DestroyPreviewIfAny()
        {
            if (_preview.Value == 0)
                return false;
            DestroyPreview();
            return true;
        }

        private static void DestroyPreview()
        {
            ActorID preview = _preview;
            _preview = ActorID.InvalidID;
            _path = string.Empty;
            _hit = null;
            if (ActorTree.GetName(preview).Length > 0)
                SceneManager.Destroy(preview);
        }

        private static void Finish()
        {
            _owner = null;
            _preview = ActorID.InvalidID;
            _path = string.Empty;
            _hit = null;
            _previewTree.Clear();
            SceneManager.HoldDirtyCheck = false;
            PlacementSurface.Reset();
            SubmeshPick.Reset();
        }

        private static HashSet<ulong> Tree(ActorID actor)
        {
            HashSet<ulong> result = new();
            Stack<ActorID> pending = new();
            pending.Push(actor);
            List<ActorID> children = new();
            while (pending.TryPop(out ActorID current) && result.Count < 65536)
            {
                if (!result.Add(current.Value))
                    continue;
                children.Clear();
                ActorTree.GetChildren(current, children);
                foreach (ActorID child in children)
                    pending.Push(child);
            }
            return result;
        }

        private static string Format(Vector3 v) => FormattableString.Invariant($"{v.x:0.##},{v.y:0.##},{v.z:0.##}");
    }
}
