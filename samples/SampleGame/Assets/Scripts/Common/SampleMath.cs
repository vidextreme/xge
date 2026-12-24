using xg.math;

namespace SampleGame
{
    // Small helpers shared by the sample components.
    internal static class SampleMath
    {
        // Turns a rotation around its own Y axis by degrees.
        public static Quaternion TurnY(Quaternion q, float degrees)
        {
            float half = degrees * MathF.PI / 360.0f;
            float s = MathF.Sin(half), c = MathF.Cos(half);
            float x = q.x * c - q.z * s;
            float y = q.y * c + q.w * s;
            float z = q.z * c + q.x * s;
            float w = q.w * c - q.y * s;
            float scale = 1.0f / MathF.Sqrt(x * x + y * y + z * z + w * w);
            return new Quaternion(x * scale, y * scale, z * scale, w * scale);
        }

        // An angle in degrees brought into [0, 360).
        public static float Wrap360(float degrees)
        {
            float wrapped = degrees % 360.0f;
            return wrapped < 0.0f ? wrapped + 360.0f : wrapped;
        }
    }
}
