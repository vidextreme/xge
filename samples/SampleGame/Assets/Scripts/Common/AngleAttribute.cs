using xg;

namespace SampleGame
{
    // Custom property drawer example, runtime half. A PropertyAttribute is plain metadata that game code puts on a
    // field ([Angle] public float Phase); it has no drawing code. The editor half, Editor/AngleDrawer.cs, is a
    // [CustomPropertyDrawer(typeof(AngleAttribute))] that draws every field marked with it. Editor scripts never ship.
    public sealed class AngleAttribute : PropertyAttribute
    {
    }
}
