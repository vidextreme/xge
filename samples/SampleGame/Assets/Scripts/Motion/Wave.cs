using xg;

namespace SampleGame
{
    // Custom type drawer example, runtime half. An ordinary struct used as a field (here inside BobData). The editor
    // half, Editor/WaveDrawer.cs, is a [CustomPropertyDrawer(typeof(Wave))], so every Wave field in the Inspector gets
    // its plot, without an attribute. It stays unmanaged so it can live in component data.
    public struct Wave
    {
        [NotchTags("m")]
        [Tooltip("Height of the wave above and below the rest position")]
        public float Amplitude;

        [NotchTags("Hz")]
        [Tooltip("Cycles per second")]
        public float Frequency;

        [NotchTags("deg")]
        [Tooltip("Where in the cycle it starts")]
        public float Phase;

        public readonly float Sample(float time) =>
            Amplitude * MathF.Sin(2.0f * MathF.PI * Frequency * time + Phase * MathF.PI / 180.0f);
    }
}
