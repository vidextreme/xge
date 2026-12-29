// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The zones a selected Mood Zone mixes with: those of the same Priority whose shape, with its blend distance, reaches
    // into this one's (compared as boxes along the world axes) and whose mood changes the same part (visuals or audio).
    internal static class MoodZoneNotes
    {
        private const long KeepMilliseconds = 500;

        private static (ulong Actor, long At, string? Text) _last;

        public static string? MixesWith(ActorID actor)
        {
            long now = Environment.TickCount64;
            if (_last.Actor == actor.Value && now - _last.At < KeepMilliseconds)
                return _last.Text;
            _last = (actor.Value, now, Find(actor));
            return _last.Text;
        }

        private static string? Find(ActorID actor)
        {
            if (!Counts(actor, out MoodZoneData zone, out bool visuals, out bool audio))
                return null;
            (Vector3 Min, Vector3 Max)? box = Reach(actor, zone);
            List<string> names = new();
            foreach (EditorScene scene in SceneManager.Scenes)
                foreach (ulong member in scene.Members.Keys)
                {
                    ActorID other = new(member);
                    if (member != actor.Value && Counts(other, out MoodZoneData data, out bool sees, out bool hears) && (visuals && sees || audio && hears) && data.Priority == zone.Priority && Overlap(box, Reach(other, data)))
                        names.Add(ActorTree.GetName(other));
                }
            if (names.Count == 0)
                return null;
            string more = names.Count > 4 ? $" and {names.Count - 4} more" : string.Empty;
            return $"Same Priority: mixes with {string.Join(", ", names.Take(4))}{more} where they overlap.";
        }

        private static bool Counts(ActorID actor, out MoodZoneData zone, out bool visuals, out bool audio)
        {
            visuals = audio = false;
            if (!ComponentData.TryGet(actor, out zone) || zone.Weight <= 0.0f || zone.Mood.IsNone || !ActorTree.IsActiveInHierarchy(actor))
                return false;
            MoodAsset? mood = MoodDraft.Of(zone.Mood.ToString())?.Draft;
            visuals = mood?.Visuals ?? true;
            audio = mood?.Audio == true;
            return visuals || audio;
        }

        // Null = everywhere.
        private static (Vector3 Min, Vector3 Max)? Reach(ActorID actor, in MoodZoneData zone)
        {
            if (zone.Shape == MoodZoneShape.Global)
                return null;
            TransformData world = Transform.Exists(actor) ? Transform.Of(actor).World : TransformData.Identity;
            float blend = MathF.Max(zone.BlendDistance, 0.0f);
            float sx = MathF.Abs(world.ScaleX), sy = MathF.Abs(world.ScaleY), sz = MathF.Abs(world.ScaleZ);
            Vector3 half;
            if (zone.Shape == MoodZoneShape.Sphere)
            {
                float radius = MathF.Abs(zone.Size.x) * 0.5f * MathF.Max(sx, MathF.Max(sy, sz)) + blend;
                half = new Vector3(radius, radius, radius);
            }
            else
            {
                float x = world.RotationX, y = world.RotationY, z = world.RotationZ, w = world.RotationW;
                float ex = MathF.Abs(zone.Size.x) * 0.5f * sx, ey = MathF.Abs(zone.Size.y) * 0.5f * sy, ez = MathF.Abs(zone.Size.z) * 0.5f * sz;
                half = new Vector3(
                    MathF.Abs(1.0f - 2.0f * (y * y + z * z)) * ex + MathF.Abs(2.0f * (x * y - w * z)) * ey + MathF.Abs(2.0f * (x * z + w * y)) * ez + blend,
                    MathF.Abs(2.0f * (x * y + w * z)) * ex + MathF.Abs(1.0f - 2.0f * (x * x + z * z)) * ey + MathF.Abs(2.0f * (y * z - w * x)) * ez + blend,
                    MathF.Abs(2.0f * (x * z - w * y)) * ex + MathF.Abs(2.0f * (y * z + w * x)) * ey + MathF.Abs(1.0f - 2.0f * (x * x + y * y)) * ez + blend);
            }
            Vector3 center = world.Position;
            return (new Vector3(center.x - half.x, center.y - half.y, center.z - half.z), new Vector3(center.x + half.x, center.y + half.y, center.z + half.z));
        }

        private static bool Overlap((Vector3 Min, Vector3 Max)? a, (Vector3 Min, Vector3 Max)? b) =>
            a is not { } p || b is not { } q || p.Min.x <= q.Max.x && q.Min.x <= p.Max.x && p.Min.y <= q.Max.y && q.Min.y <= p.Max.y && p.Min.z <= q.Max.z && q.Min.z <= p.Max.z;
    }
}
