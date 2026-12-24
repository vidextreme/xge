using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace SampleGame.Editor
{
    // Attribute drawer example. [CustomPropertyDrawer(typeof(AngleAttribute))] draws every field marked [Angle]
    // (see Scripts/Common/AngleAttribute.cs and Orbiter.Phase). OnGUI gets a SerializedProperty: read and write the value
    // through it (FloatValue here), which writes straight into the live component. NumberFieldDrawing.Draw draws the
    // standard number row; below it a dial shows the angle and can be dragged.
    [CustomPropertyDrawer(typeof(AngleAttribute))]
    public sealed class AngleDrawer : PropertyDrawer
    {
        private const float DialSize = 44.0f;

        public override void OnGUI(SerializedProperty property, string label)
        {
            NumberFieldDrawing.Draw(property, label);
            using var canvas = Gui.Canvas("##angle_dial", new Vector2(0.0f, DialSize));
            Rect bounds = new(new Vector2(0.0f, 0.0f), canvas.Size);
            float radius = DialSize * 0.5f - 3.0f;
            Vector2 center = new(bounds.min.x + bounds.Size.x * 0.5f, bounds.min.y + DialSize * 0.5f);
            if ((canvas.Interaction & Result.Active) != 0)
            {
                Vector2 mouse = Gui.MousePosition;
                float degrees = MathF.Atan2(center.y - mouse.y, mouse.x - center.x) * 180.0f / MathF.PI;
                property.FloatValue = degrees < 0.0f ? degrees + 360.0f : degrees;
            }
            float radians = property.FloatValue * MathF.PI / 180.0f;
            Vector2 tip = new(center.x + MathF.Cos(radians) * radius, center.y - MathF.Sin(radians) * radius);
            canvas.Draw.CircleFilled(center, radius, Style.Color(StyleColor.SegmentBg));
            canvas.Draw.Circle(center, radius, Style.Color(StyleColor.Outline));
            canvas.Draw.Line(new Vector2(center.x - radius, center.y), new Vector2(center.x + radius, center.y), Style.Color(StyleColor.Grid));
            canvas.Draw.Line(center, tip, Style.Color(StyleColor.Accent), 2.0f);
            canvas.Draw.CircleFilled(tip, 3.0f, Style.Color(StyleColor.Accent));
            Gui.Tooltip("Drag to set the angle");
        }
    }
}
