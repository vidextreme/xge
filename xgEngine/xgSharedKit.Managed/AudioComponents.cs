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
            if (Audio.TryGetAcoustics(Current, out AudioAcoustics acoustics))
                for (int ray = 0; ray < acoustics.RayCount; ray++)
                {
                    float gain = Math.Clamp(acoustics.RayGain(ray), 0.0f, 1.0f);
                    Gizmos.Color = new Color(0.9f + (0.35f - 0.9f) * gain, 0.3f + (0.76f - 0.3f) * gain, 0.25f + (0.48f - 0.25f) * gain, ray == 0 ? 1.0f : 0.5f);
                    Gizmos.DrawLine(acoustics.Listener, acoustics.RayEnd(ray));
                }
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
}
