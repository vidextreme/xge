// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.math;

namespace xg
{
    // The fields and AudioSourceFlags are generated from xgAudio.h (Generated/xgAudio.generated.cs).
    public partial struct AudioSourceData
    {
        public static AudioSourceData Default => new()
        {
            Volume = 1.0f,
            Pitch = 1.0f,
            SpatialBlend = 1.0f,
            Priority = Audio.DefaultPriority,
            Flags = AudioSourceFlags.PlayOnStart | AudioSourceFlags.Doppler | AudioSourceFlags.Occlusion | AudioSourceFlags.Transmission,
            ConeInnerAngle = 360.0f,
            ConeOuterAngle = 360.0f,
        };
    }

    public partial struct ReverbZoneData
    {
        public static ReverbZoneData Default => new()
        {
            Shape = ReverbZoneShape.Box,
            Size = new Vector3(10.0f, 5.0f, 10.0f),
            BlendDistance = 2.0f,
            Decay = 1.5f,
            Wet = 0.4f,
        };
    }

    public partial struct AudioPortalData
    {
        public static AudioPortalData Default => new() { Size = new Vector2(1.0f, 2.1f), Strength = 1.0f };
    }

    // What the audio components draw in the Scene view.
    [Flags]
    public enum AudioOverlays
    {
        None = 0,
        Distances = 1,
        Rays = 2,
        ReverbZones = 4,
        Portals = 8,
        All = Distances | Rays | ReverbZones | Portals,
    }

    // One setting for every script module: each has its own copy of this library, so it is kept with the process.
    public static class AudioGizmos
    {
        private const string Key = "xge.AudioOverlays";

        public static AudioOverlays Shown
        {
            get => AppContext.GetData(Key) is int shown ? (AudioOverlays)shown : AudioOverlays.All;
            set => AppContext.SetData(Key, (int)value);
        }

        public static bool Shows(AudioOverlays overlay) => (Shown & overlay) != 0;
    }

    // Plays an audio event from its actor in play mode: when the scene starts (Play On Start) or through Play. The event
    // gives the clip, volume, pitch and distances; the source adjusts them. Heard from the AudioListener.
    [ComponentIcon("Audio", Color = "#5BC27A")]
    [RequireComponent(typeof(Transform))]
    public sealed class AudioSource : ComponentDataSet<AudioSourceData>, IDrawGizmos
    {
        protected override void OnAttached()
        {
            ref AudioSourceData data = ref Data1;
            if (data.Volume == 0.0f && data.Pitch == 0.0f && data.ConeOuterAngle == 0.0f)
                data = AudioSourceData.Default;
        }

        public AudioEvent Event
        {
            get => Data1.Event;
            set => Data1.Event = value;
        }

        // Multiplies the event's volume.
        public float Volume
        {
            get => Data1.Volume;
            set => Data1.Volume = MathF.Max(value, 0.0f);
        }

        public float Pitch
        {
            get => Data1.Pitch;
            set => Data1.Pitch = MathF.Max(value, 0.05f);
        }

        // 0 (most important) to 255.
        public int Priority
        {
            get => (int)Data1.Priority;
            set => Data1.Priority = (uint)Math.Clamp(value, 0, 255);
        }

        // 0 = 2D, 1 = fully 3D.
        public float SpatialBlend
        {
            get => Data1.SpatialBlend;
            set => Data1.SpatialBlend = Math.Clamp(value, 0.0f, 1.0f);
        }

        public bool Loop
        {
            get => (Data1.Flags & AudioSourceFlags.Loop) != 0;
            set => Data1.Flags = value ? Data1.Flags | AudioSourceFlags.Loop : Data1.Flags & ~AudioSourceFlags.Loop;
        }

        public bool PlayOnStart
        {
            get => (Data1.Flags & AudioSourceFlags.PlayOnStart) != 0;
            set => Data1.Flags = value ? Data1.Flags | AudioSourceFlags.PlayOnStart : Data1.Flags & ~AudioSourceFlags.PlayOnStart;
        }

        // Walls between the source and the listener make it quieter.
        public bool Occlusion
        {
            get => (Data1.Flags & AudioSourceFlags.Occlusion) != 0;
            set => Data1.Flags = value ? Data1.Flags | AudioSourceFlags.Occlusion : Data1.Flags & ~AudioSourceFlags.Occlusion;
        }

        // Sound gets through walls, by their physics material; off = a wall stops it whole.
        public bool Transmission
        {
            get => (Data1.Flags & AudioSourceFlags.Transmission) != 0;
            set => Data1.Flags = value ? Data1.Flags | AudioSourceFlags.Transmission : Data1.Flags & ~AudioSourceFlags.Transmission;
        }

        // How big it is, for walls that hide only part of it.
        public float SourceRadius
        {
            get => Data1.SourceRadius;
            set => Data1.SourceRadius = MathF.Max(value, 0.0f);
        }

        public bool IsPlaying => Current.IsPlaying;

        // The play it started last, while it runs.
        public AudioPlay Current => Audio.SourcePlay(Actor.ID);

        // Plays Event from the start; what it played before stops.
        public AudioPlay Play() => Audio.PlaySource(Actor.ID);

        public void Stop(float fadeSeconds = 0.0f) => Audio.StopSource(Actor.ID, fadeSeconds);

        public void Pause() => Current.Pause();

        public void Resume() => Current.Resume();

        // Plays another event from the actor next to the source's own.
        public AudioPlay PlayOneShot(AudioEvent audioEvent)
        {
            AudioPlayOptions options = AudioPlayOptions.At(Actor);
            options.Volume = Data1.Volume;
            options.Priority = (int)Data1.Priority;
            return Audio.Play(audioEvent, options);
        }

        public void OnDrawGizmos(in GizmoContext context)
        {
            if (!context.HasTransform || !context.IsSelected)
                return;
            AudioSourceData data = Data1;
            if (data.SpatialBlend <= 0.0f || !Audio.TryGetDistances(data.Event, out float min, out float max, out bool spatial) || !spatial)
                return;
            if (data.MinDistance > 0.0f)
                min = data.MinDistance;
            if (data.MaxDistance > 0.0f)
                max = data.MaxDistance;
            if (AudioGizmos.Shows(AudioOverlays.Rays) && Audio.TryGetAcoustics(Current, out AudioAcoustics acoustics))
                DrawRays(acoustics);
            if (!AudioGizmos.Shows(AudioOverlays.Distances))
                return;
            Vector3 zero = new(0.0f, 0.0f, 0.0f);
            TransformData pose = context.World;
            pose.ScaleX = pose.ScaleY = pose.ScaleZ = 1.0f;
            using (Gizmos.Local(pose))
            {
                Gizmos.Color = new Color(0.35f, 0.76f, 0.48f, 1.0f);
                Gizmos.DrawWireSphere(zero, min);
                Gizmos.Color = new Color(0.35f, 0.76f, 0.48f, 0.35f);
                Gizmos.DrawWireSphere(zero, MathF.Max(max, min));
                if (data.SourceRadius > 0.0f)
                {
                    Gizmos.Color = new Color(0.95f, 0.8f, 0.35f, 0.8f);
                    Gizmos.DrawWireSphere(zero, data.SourceRadius);
                }
                if (data.ConeOuterAngle >= 360.0f)
                    return;
                float length = MathF.Min(MathF.Max(max, min) * 0.25f, 5.0f);
                Gizmos.Color = new Color(0.95f, 0.8f, 0.35f, 1.0f);
                DrawCone(data.ConeInnerAngle, length);
                Gizmos.Color = new Color(0.95f, 0.8f, 0.35f, 0.4f);
                DrawCone(data.ConeOuterAngle, length);
            }
        }

        // Green = clear, amber = through a wall, red = blocked; cyan = the way through a portal.
        private static void DrawRays(in AudioAcoustics acoustics)
        {
            for (int ray = 0; ray < acoustics.RayCount; ray++)
            {
                float gain = acoustics.RayGain(ray);
                float alpha = ray == 0 ? 1.0f : 0.5f;
                Gizmos.Color = gain > 0.99f ? new Color(0.35f, 0.76f, 0.48f, alpha) : gain > 0.01f ? new Color(0.94f, 0.72f, 0.29f, alpha) : new Color(0.91f, 0.36f, 0.36f, alpha);
                Gizmos.DrawLine(acoustics.Listener, acoustics.RayEnd(ray));
            }
            if (acoustics.Portal.Value == 0 || acoustics.RayCount == 0)
                return;
            Gizmos.Color = new Color(0.31f, 0.82f, 0.88f, 1.0f);
            Gizmos.DrawLine(acoustics.Listener, acoustics.PortalPoint);
            Gizmos.DrawLine(acoustics.PortalPoint, acoustics.RayEnd(0));
        }

        private static void DrawCone(float angle, float length)
        {
            float half = Math.Clamp(angle, 0.0f, 360.0f) * 0.5f * MathF.PI / 180.0f;
            float radius = MathF.Sin(half) * length;
            float forward = MathF.Cos(half) * length;
            Gizmos.DrawWireCircle(new Vector3(0.0f, 0.0f, forward), new Vector3(0.0f, 0.0f, 1.0f), radius);
            Vector3 zero = new(0.0f, 0.0f, 0.0f);
            Gizmos.DrawLine(zero, new Vector3(radius, 0.0f, forward));
            Gizmos.DrawLine(zero, new Vector3(-radius, 0.0f, forward));
            Gizmos.DrawLine(zero, new Vector3(0.0f, radius, forward));
            Gizmos.DrawLine(zero, new Vector3(0.0f, -radius, forward));
        }
    }

    // Where the scene is heard from in play mode. Without one, the main camera is used.
    [ComponentIcon("Audio", Color = "#6FA8DC")]
    [RequireComponent(typeof(Transform))]
    public sealed class AudioListener : ComponentDataSet<AudioListenerData>
    {
        // The listener with the highest priority is used.
        public int Priority
        {
            get => Data1.Priority;
            set => Data1.Priority = value;
        }
    }

    // A room's echo, for the listener inside it: a hall, a closet, a cave. Where zones overlap the highest Priority wins,
    // and Blend Distance fades one into the next.
    [ComponentIcon("Sphere", Color = "#A078DC")]
    [RequireComponent(typeof(Transform))]
    public sealed class ReverbZone : ComponentDataSet<ReverbZoneData>, IDrawGizmos
    {
        protected override void OnAttached()
        {
            ref ReverbZoneData data = ref Data1;
            if (data.Decay == 0.0f && data.Wet == 0.0f && data.Size.x == 0.0f)
                data = ReverbZoneData.Default;
        }

        public ReverbZoneShape Shape
        {
            get => Data1.Shape;
            set => Data1.Shape = value;
        }

        public Vector3 Size
        {
            get => Data1.Size;
            set => Data1.Size = new Vector3(MathF.Abs(value.x), MathF.Abs(value.y), MathF.Abs(value.z));
        }

        public float BlendDistance
        {
            get => Data1.BlendDistance;
            set => Data1.BlendDistance = MathF.Max(value, 0.0f);
        }

        // Seconds until the echo has died away.
        public float Decay
        {
            get => Data1.Decay;
            set => Data1.Decay = Math.Clamp(value, 0.1f, 20.0f);
        }

        // 0 = none, 1 = as much echo as sound.
        public float Wet
        {
            get => Data1.Wet;
            set => Data1.Wet = Math.Clamp(value, 0.0f, 1.0f);
        }

        public int Priority
        {
            get => Data1.Priority;
            set => Data1.Priority = value;
        }

        public void OnDrawGizmos(in GizmoContext context)
        {
            ReverbZoneData data = Data1;
            if (!context.HasTransform || data.Shape == ReverbZoneShape.Global || !AudioGizmos.Shows(AudioOverlays.ReverbZones))
                return;
            TransformData world = context.World;
            TransformData pose = world;
            pose.ScaleX = pose.ScaleY = pose.ScaleZ = 1.0f;
            Vector3 zero = new(0.0f, 0.0f, 0.0f);
            float blend = context.IsSelected ? MathF.Max(data.BlendDistance, 0.0f) : 0.0f;
            Color color = new(0.63f, 0.47f, 0.86f, context.IsSelected ? 1.0f : 0.35f);
            Color faint = new(color.r, color.g, color.b, 0.3f);
            using (Gizmos.Local(pose))
            {
                Gizmos.Color = color;
                if (data.Shape == ReverbZoneShape.Box)
                {
                    Vector3 size = new(MathF.Abs(data.Size.x * world.ScaleX), MathF.Abs(data.Size.y * world.ScaleY), MathF.Abs(data.Size.z * world.ScaleZ));
                    Gizmos.DrawWireCube(zero, size);
                    Gizmos.Color = faint;
                    if (blend > 0.0f)
                        Gizmos.DrawWireCube(zero, new Vector3(size.x + blend * 2.0f, size.y + blend * 2.0f, size.z + blend * 2.0f));
                    return;
                }
                float radius = MathF.Abs(data.Size.x) * 0.5f * MathF.Max(MathF.Abs(world.ScaleX), MathF.Max(MathF.Abs(world.ScaleY), MathF.Abs(world.ScaleZ)));
                Gizmos.DrawWireSphere(zero, radius);
                Gizmos.Color = faint;
                if (blend > 0.0f)
                    Gizmos.DrawWireSphere(zero, radius + blend);
            }
        }
    }

    // An opening (a doorway, a window) in the actor's XY plane. A source behind a wall is heard from it when that is the
    // louder way. A door needs no link: its collider in the opening muffles what passes.
    [ComponentIcon("Rect", Color = "#4FD0E0")]
    [RequireComponent(typeof(Transform))]
    public sealed class AudioPortal : ComponentDataSet<AudioPortalData>, IDrawGizmos
    {
        protected override void OnAttached()
        {
            ref AudioPortalData data = ref Data1;
            if (data.Size.x == 0.0f && data.Size.y == 0.0f)
                data = AudioPortalData.Default;
        }

        // Width and height in metres.
        public Vector2 Size
        {
            get => Data1.Size;
            set => Data1.Size = new Vector2(MathF.Abs(value.x), MathF.Abs(value.y));
        }

        // 0 = off, 1 = everything passes.
        public float Strength
        {
            get => Data1.Strength;
            set => Data1.Strength = Math.Clamp(value, 0.0f, 1.0f);
        }

        public void OnDrawGizmos(in GizmoContext context)
        {
            if (!context.HasTransform || !AudioGizmos.Shows(AudioOverlays.Portals))
                return;
            float x = Data1.Size.x * 0.5f, y = Data1.Size.y * 0.5f;
            Vector3 a = new(-x, -y, 0.0f), b = new(x, -y, 0.0f), c = new(x, y, 0.0f), d = new(-x, y, 0.0f);
            using (Gizmos.Local(context.World))
            {
                Gizmos.Color = new Color(0.31f, 0.82f, 0.88f, context.IsSelected ? 1.0f : 0.5f);
                Gizmos.DrawLine(a, b);
                Gizmos.DrawLine(b, c);
                Gizmos.DrawLine(c, d);
                Gizmos.DrawLine(d, a);
                if (!context.IsSelected)
                    return;
                Gizmos.Color = new Color(0.31f, 0.82f, 0.88f, 0.4f);
                Gizmos.DrawLine(a, c);
                Gizmos.DrawLine(b, d);
            }
        }
    }
}
