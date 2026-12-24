using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace SampleGame.Editor
{
    // Type drawer example. [CustomPropertyDrawer(typeof(Wave))] draws every Wave field, with no attribute needed
    // (see Scripts/Motion/Wave.cs and BobData). A struct property has Children: drawing them with EditorGUI.PropertyField
    // keeps their own drawers and tooltips and writes changes back up the path into the live component. The values are
    // read through the children too, because the live Wave comes from the game's load context, not this one.
    [CustomPropertyDrawer(typeof(Wave))]
    public sealed class WaveDrawer : PropertyDrawer
    {
        private const float PlotHeight = 48.0f;
        private const float PlotSeconds = 4.0f;
        private const int PlotPoints = 96;

        public override void OnGUI(SerializedProperty property, string label)
        {
            using (Gui.Font(FontStyle.Bold))
                Gui.Label(label);
            float amplitude = 0.0f, frequency = 0.0f, phase = 0.0f;
            foreach (SerializedProperty child in property.Children)
            {
                EditorGUI.PropertyField(child);
                switch (child.Name)
                {
                    case nameof(Wave.Amplitude): amplitude = child.FloatValue; break;
                    case nameof(Wave.Frequency): frequency = child.FloatValue; break;
                    case nameof(Wave.Phase): phase = child.FloatValue; break;
                }
            }
            Wave wave = new() { Amplitude = amplitude, Frequency = frequency, Phase = phase };
            using var canvas = Gui.Canvas("##wave_plot", new Vector2(0.0f, PlotHeight));
            Rect bounds = new(new Vector2(0.0f, 0.0f), canvas.Size);
            float middle = (bounds.min.y + bounds.max.y) * 0.5f;
            float scale = (PlotHeight * 0.5f - 4.0f) / MathF.Max(MathF.Abs(amplitude), 0.01f);
            canvas.Draw.RectFilled(bounds, Style.Color(StyleColor.SegmentBg), 3.0f);
            canvas.Draw.Line(new Vector2(bounds.min.x, middle), new Vector2(bounds.max.x, middle), Style.Color(StyleColor.Grid));
            Span<Vector2> points = stackalloc Vector2[PlotPoints];
            for (int i = 0; i < PlotPoints; i++)
            {
                float t = (float)i / (PlotPoints - 1);
                points[i] = new Vector2(bounds.min.x + t * bounds.Size.x, middle - wave.Sample(t * PlotSeconds) * scale);
            }
            canvas.Draw.Polyline(points, Style.Color(StyleColor.Accent), false, 1.5f);
            canvas.Draw.Text(new Vector2(bounds.min.x + 4.0f, bounds.min.y + 2.0f), Style.Color(StyleColor.TextDim), $"{PlotSeconds:0} s");
        }
    }
}
