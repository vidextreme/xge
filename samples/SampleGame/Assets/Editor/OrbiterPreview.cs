using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace SampleGame.Editor
{
    // Custom Inspector card example. A class in Editor scripts that implements IComponentPreview is registered
    // automatically and draws an extra card under the component named by ComponentType (its full name). The component
    // object comes from the game's load context, so it can't be cast to Orbiter here: read (or write) it through
    // SerializedObject/FindProperty. Buttons for game methods need no editor code: see [InspectorButton] in Orbiter.
    public sealed class OrbiterPreview : IComponentPreview
    {
        private const float PlotHeight = 120.0f;

        public string ComponentType => "SampleGame.Orbiter";
        public string Title => "Orbit";
        public Icon Icon => Icon.Globe;

        public void OnGUI(ActorID actor, object component)
        {
            SerializedObject orbiter = new(component);
            float radius = orbiter.FindProperty("Radius")?.FloatValue ?? 0.0f;
            float speed = orbiter.FindProperty("Speed")?.FloatValue ?? 0.0f;
            float phase = orbiter.FindProperty("Phase")?.FloatValue ?? 0.0f;

            using (var canvas = Gui.Canvas("##orbit", new Vector2(0.0f, PlotHeight)))
            {
                Rect bounds = new(new Vector2(0.0f, 0.0f), canvas.Size);
                Vector2 center = new((bounds.min.x + bounds.max.x) * 0.5f, (bounds.min.y + bounds.max.y) * 0.5f);
                float ring = PlotHeight * 0.5f - 10.0f;
                float radians = phase * MathF.PI / 180.0f;
                Vector2 body = new(center.x + MathF.Cos(radians) * ring, center.y - MathF.Sin(radians) * ring);
                float ahead = radians + (speed >= 0.0f ? 0.35f : -0.35f);
                Vector2 arrow = new(center.x + MathF.Cos(ahead) * ring, center.y - MathF.Sin(ahead) * ring);
                canvas.Draw.RectFilled(bounds, Style.Color(StyleColor.ViewportBg), 4.0f);
                canvas.Draw.Circle(center, ring, Style.Color(StyleColor.Outline), 1.5f);
                canvas.Draw.Line(body, arrow, Style.Color(StyleColor.TextDim), 1.5f);
                canvas.Draw.CircleFilled(center, 6.0f, Style.Color(StyleColor.IconWarning));
                canvas.Draw.CircleFilled(body, 5.0f, Style.Color(StyleColor.Accent));
                canvas.Draw.Text(new Vector2(bounds.min.x + 6.0f, bounds.min.y + 4.0f), Style.Color(StyleColor.TextDim), ActorTree.GetName(actor));
            }
            float period = MathF.Abs(speed) > 0.001f ? 360.0f / MathF.Abs(speed) : float.PositiveInfinity;
            Gui.PropertyLabel("Radius", $"{radius:0.##} m");
            Gui.PropertyLabel("Period", float.IsInfinity(period) ? "stopped" : $"{period:0.#} s per turn{(speed < 0.0f ? ", reversed" : "")}");
        }
    }
}
