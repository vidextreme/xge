// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // A material shown on a mesh actor while it is dragged over it: the actor's MeshRenderer data is saved, the
    // material written into one submesh entry (or, for the whole actor, the fallback material and every entry), and the
    // saved data put back when the drag moves on, leaves or is cancelled. Commit keeps the write. The data is reached
    // through the shared native pool, so it works whichever module's component draws the actor.
    internal static class MaterialDropPreview
    {
        private static ActorID _actor;
        private static ResourceGUID? _submesh;
        private static string _material = string.Empty;
        private static MeshRendererData _saved;
        private static bool _applied;

        public static bool IsApplied => _applied;

        // Shows material on the actor (submesh null = the whole actor); a no-op when that is already shown.
        public static void Show(ActorID actor, ResourceGUID? submesh, string material)
        {
            if (_applied && _actor.Value == actor.Value && Nullable.Equals(_submesh, submesh) && _material == material)
                return;
            Restore();
            if (!ComponentData.TryGet(actor, out MeshRendererData data))
                return;
            _saved = data;
            Write(ref data, submesh, AssetReference.FromText(material));
            ComponentData.Get<MeshRendererData>(actor) = data;
            (_actor, _submesh, _material, _applied) = (actor, submesh, material, true);
            SceneManager.HoldDirtyCheck = true;
        }

        public static void Restore()
        {
            if (!_applied)
                return;
            if (ComponentData.Has<MeshRendererData>(_actor))
                ComponentData.Get<MeshRendererData>(_actor) = _saved;
            Clear();
        }

        // Keeps the shown material; returns the actor it was applied to (InvalidID when nothing was shown).
        public static ActorID Commit()
        {
            ActorID actor = _applied ? _actor : ActorID.InvalidID;
            Clear();
            if (actor.Value != 0)
                SceneManager.Touch(SceneManager.SceneOf(actor));
            return actor;
        }

        // Applies the material at once, without a preview (a Hierarchy or hook drop).
        public static bool Apply(ActorID actor, ResourceGUID? submesh, string material)
        {
            if (!ComponentData.TryGet(actor, out MeshRendererData data))
                return false;
            Write(ref data, submesh, AssetReference.FromText(material));
            ComponentData.Get<MeshRendererData>(actor) = data;
            SceneManager.Touch(SceneManager.SceneOf(actor));
            return true;
        }

        private static void Write(ref MeshRendererData data, ResourceGUID? submesh, AssetReference material)
        {
            if (submesh is { } item)
            {
                int index = data.EnsureSubmesh(item);
                if (index >= 0)
                {
                    MeshRendererSubmesh entry = data.GetSubmesh(index);
                    entry.Material = material;
                    data.SetSubmesh(index, entry);
                    return;
                }
            }
            data.Material = material;
            for (int i = 0; i < Math.Min((int)data.SubmeshCount, MeshRendererData.MaxSubmeshes); i++)
            {
                MeshRendererSubmesh entry = data.GetSubmesh(i);
                entry.Material = material;
                data.SetSubmesh(i, entry);
            }
        }

        private static void Clear()
        {
            _applied = false;
            _actor = ActorID.InvalidID;
            _submesh = null;
            _material = string.Empty;
            SceneManager.HoldDirtyCheck = false;
        }
    }
}
