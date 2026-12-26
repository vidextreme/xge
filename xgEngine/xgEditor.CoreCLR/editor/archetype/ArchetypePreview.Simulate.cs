// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The Simulate bar over the preview: [Simulate][v], then [Stop][Pause][Step] time [v] while it plays, with Simulate and Stop
    // in the same place. While it plays the preview follows the simulation, and dragging an Object pulls it.
    public sealed unsafe partial class ArchetypePreview
    {
        private const string SimulatePopup = "archetype_simulate_options";
        private const float SimulateHeight = 22.0f;
        private const float SimulateMenuWidth = 190.0f;
        private const float SimulateTimeWidth = 62.0f;

        private Vector2 _simulateMenuPosition;
        private int _openSimulateDelay = -1;
        private bool _leftDown;
        private bool _pulling;
        private Vector3 _pullPoint;
        private Vector3 _pullTarget;
        private Vector2 _lastSize;

        // Shows the Simulate bar (the Archetype Editor; the Inspector's preview has none).
        public bool CanSimulate { get; set; }
        // The Object a drag took hold of.
        public Action<string>? Pulled { get; set; }

        // Opens the Simulate options after this many frames (test hook).
        public void OpenSimulateOptions(int frames) => _openSimulateDelay = frames;

        private static ArchetypeSimulator? SimulationOf(ArchetypeToolDriver? driver) =>
            driver is not null && ArchetypeSimulator.Current is { } current && ReferenceEquals(current.Driver, driver) ? current : null;

        private static Color32 SimulateColor(ArchetypeSimulator simulator) => PlayMode.OutlineColor(simulator.Paused ? PlayState.Paused : PlayState.Playing);

        private void DrawSimulateBar(ArchetypeToolDriver? driver, Vector2 size)
        {
            if (!CanSimulate)
                return;
            ArchetypeSimulator? simulator = SimulationOf(driver);
            Painter draw = Gui.Draw;
            float main = MathF.Max(ToggleButton.Measure("Simulate", null, false), ToggleButton.Measure("Stop", null, false));
            const float cell = 24.0f, chevron = 18.0f, gap = 2.0f, pad = 2.0f;
            float buttons = pad + main + gap + cell + gap + cell + gap + chevron + pad;
            bool showTime = size.x >= buttons + SimulateTimeWidth + 34.0f;
            float full = showTime ? buttons + SimulateTimeWidth : buttons;
            float width = simulator is null ? pad + main + gap + chevron + pad : full;
            float left = MathF.Round(MathF.Max(MathF.Min(size.x * 0.5f - 60.0f, size.x - full - 4.0f), 30.0f));
            Rect bar = Rect.FromXYWH(left, 4.0f, width, SimulateHeight + pad * 2.0f);
            Color32 back = Style.Color(StyleColor.SegmentBg);
            draw.RectFilled(bar, new Color32(back.r, back.g, back.b, 235), 4.0f);
            draw.Rect(bar, simulator is null ? Style.Color(StyleColor.Border) : SimulateColor(simulator), 4.0f);

            float x = left + pad, y = bar.min.y + pad;
            Rect Next(float w)
            {
                Rect rect = Rect.FromXYWH(x, y, w, SimulateHeight);
                x += w + gap;
                return rect;
            }

            if (simulator is null)
            {
                string? blocked = ArchetypeSimulator.Blocked(driver);
                if (ToggleButton.Draw(draw, "##simulate", Next(main), Icon.Play, null, "Simulate", null, blocked ?? "Play the physics and scripts of the elements",
                    false, blocked is null, ToggleDot.None).Clicked() && driver is not null)
                    ArchetypeSimulator.Start(driver);
            }
            else
            {
                Rect stop = Next(main);
                bool stopped = ToggleButton.Draw(draw, "##simulate", stop, Icon.None, null, null, null, "Stop and put every element back", false, true, ToggleDot.None).Clicked();
                draw.RectFilled(Rect.FromXYWH(stop.min.x + 8.0f, MathF.Round(stop.Center.y - 5.0f), 10.0f, 10.0f), Style.Color(StyleColor.Text), 1.0f);
                draw.Text(new Vector2(stop.min.x + 26.0f, MathF.Round(stop.Center.y - Gui.MeasureText("A").y * 0.5f)), Style.Color(StyleColor.Text), "Stop");
                if (ToggleButton.Draw(draw, "##simulate_pause", Next(cell), simulator.Paused ? Icon.Play : Icon.Pause, null, null, null,
                    simulator.Paused ? "Resume" : "Pause", false, true, ToggleDot.None).Clicked())
                    simulator.Paused = !simulator.Paused;
                if (ToggleButton.Draw(draw, "##simulate_step", Next(cell), Icon.Step, null, null, null, "Step one update", false, true, ToggleDot.None).Clicked())
                    simulator.Step();
                if (showTime)
                {
                    using FontScope mono = Gui.Font(FontStyle.Mono);
                    string time = simulator.Time.ToString("0.00", CultureInfo.InvariantCulture) + " s";
                    Vector2 measure = Gui.MeasureText(time);
                    draw.Text(new Vector2(MathF.Round(x + SimulateTimeWidth - 8.0f - measure.x), MathF.Round(y + (SimulateHeight - measure.y) * 0.5f)), Style.Color(StyleColor.TextDim), time);
                    x += SimulateTimeWidth;
                }
                if (stopped)
                    simulator.Stop();
            }

            Rect options = Next(chevron);
            Result more = ToggleButton.Draw(draw, "##simulate_options", options, Icon.None, null, null, null, "Simulate options", false, true, ToggleDot.None);
            Vector2 c = options.Center;
            draw.TriangleFilled(new Vector2(c.x - 4.0f, c.y - 2.0f), new Vector2(c.x + 4.0f, c.y - 2.0f), new Vector2(c.x, c.y + 3.0f), Style.Color(StyleColor.Text));
            if (more.Clicked() || _openSimulateDelay == 0)
            {
                _simulateMenuPosition = new Vector2(MathF.Max(MathF.Min(options.max.x, size.x - 4.0f) - SimulateMenuWidth, 4.0f), bar.max.y + 2.0f);
                Gui.OpenPopup(SimulatePopup);
            }
            if (_openSimulateDelay >= 0)
                _openSimulateDelay--;
            DrawSimulateOptions();
        }

        private void DrawSimulateOptions()
        {
            using var popup = Gui.Popup(SimulatePopup, _simulateMenuPosition, new Vector2(SimulateMenuWidth, 0.0f));
            if (!popup.IsOpen)
                return;
            using var canvas = Gui.Canvas("##archetype_simulate_rows", new Vector2(SimulateMenuWidth, (MenuRowHeight + 2.0f) * 4.0f + 13.0f));
            Painter draw = canvas.Draw;
            float y = 4.0f;
            bool Row(string id, string label, string tooltip, bool on)
            {
                bool clicked = ToggleButton.Draw(draw, id, Rect.FromXYWH(4.0f, y, SimulateMenuWidth - 8.0f, MenuRowHeight), Icon.None, null, label, null, tooltip, on, true, ToggleDot.Check).Clicked();
                y += MenuRowHeight + 2.0f;
                return clicked;
            }
            if (Row("##sim_physics", "Physics", "Bodies, colliders and joints", ArchetypeSimulator.Physics))
                ArchetypeSimulator.Physics = !ArchetypeSimulator.Physics;
            if (Row("##sim_logic", "Logic", "Scripts and other updates on the elements", ArchetypeSimulator.Logic))
                ArchetypeSimulator.Logic = !ArchetypeSimulator.Logic;
            draw.Line(new Vector2(6.0f, y + 2.5f), new Vector2(SimulateMenuWidth - 6.0f, y + 2.5f), Style.Color(StyleColor.Border));
            y += 5.0f;
            if (Row("##sim_ground", "Ground", "A floor under the archetype", ArchetypeSimulator.Ground))
                ArchetypeSimulator.Ground = !ArchetypeSimulator.Ground;
            if (Row("##sim_drop", "Drop from 0.5 m", "Start above the ground, from the next Simulate", ArchetypeSimulator.Drop))
                ArchetypeSimulator.Drop = !ArchetypeSimulator.Drop;
        }

        // The floor and the playing outline, under the archetype.
        private void DrawSimulateBack(Painter draw, ArchetypeToolDriver? driver, Rect area)
        {
            if (SimulationOf(driver) is not { HasGround: true } simulator)
                return;
            Vector2 size = new(area.Width, area.Height);
            float spacing = MathF.Pow(10.0f, MathF.Round(MathF.Log10(MathF.Max(_radius, 0.01f)))) * 0.5f;
            const int half = 8;
            float reach = spacing * half;
            float cx = MathF.Round(_center.x / spacing) * spacing, cz = MathF.Round(_center.z / spacing) * spacing;
            Color32 line = new(200, 205, 215, 60);
            draw.PushClip(area);
            for (int i = -half; i <= half; i++)
            {
                float o = i * spacing;
                Segment(draw, size, new Vector3(cx + o, simulator.GroundHeight, cz - reach), new Vector3(cx + o, simulator.GroundHeight, cz + reach), line, 1.0f);
                Segment(draw, size, new Vector3(cx - reach, simulator.GroundHeight, cz + o), new Vector3(cx + reach, simulator.GroundHeight, cz + o), line, 1.0f);
            }
            draw.PopClip();
        }

        private void DrawSimulateFront(ArchetypeToolDriver? driver, Vector2 size)
        {
            if (SimulationOf(driver) is not { } simulator)
                return;
            Painter draw = Gui.Draw;
            draw.Rect(Rect.FromXYWH(1.0f, 1.0f, size.x - 2.0f, size.y - 2.0f), SimulateColor(simulator), 4.0f, 2.0f);
            if (_pulling && Project(size, _pullTarget.x, _pullTarget.y, _pullTarget.z, out Vector2 target))
                draw.Circle(target, 7.0f, Style.Color(StyleColor.Accent), 2.0f);
        }

        private Vector3 RayAt(Vector2 size, Vector2 at, out Vector3 forward)
        {
            Vector3 eye = Eye();
            forward = Normalize(_center - eye);
            Vector3 right = Normalize(Cross(new Vector3(0.0f, 1.0f, 0.0f), forward));
            Vector3 up = Cross(forward, right);
            float t = MathF.Tan(FovY * 0.5f);
            return forward + right * ((at.x / size.x * 2.0f - 1.0f) * t * size.x / size.y) + up * ((1.0f - at.y / size.y * 2.0f) * t);
        }

        // Left drag on a simulated Object pulls it in the plane facing the camera; true while it does, so the camera stays.
        private bool UpdatePull(ArchetypeToolDriver? driver, Vector2 size)
        {
            bool down = (_state.Flags & SceneViewFlags.LeftDown) != 0;
            bool pressed = down && !_leftDown;
            _leftDown = down;
            _lastSize = size;
            ArchetypeSimulator? simulator = SimulationOf(driver);
            if (simulator is null || size.x <= 0.0f || size.y <= 0.0f)
                return _pulling = false;
            if (pressed)
                Pull(simulator, size, _state.MousePosition);
            else if (_pulling && !down && !_heldByHook)
                EndPull();
            if (_pulling && down)
                PullTo(size, _state.MousePosition);
            return _pulling;
        }

        private bool _heldByHook;

        private ArchetypeNodeAsset? Pull(ArchetypeSimulator simulator, Vector2 size, Vector2 at)
        {
            Vector3 ray = RayAt(size, at, out _);
            ArchetypeNodeAsset? node = simulator.Grab(Eye(), ray * (_radius * 100.0f), out _pullPoint);
            _pulling = node is not null;
            _pullTarget = _pullPoint;
            if (node is not null)
                Pulled?.Invoke(node.Id);
            return node;
        }

        private void PullTo(Vector2 size, Vector2 at)
        {
            Vector3 eye = Eye();
            Vector3 ray = RayAt(size, at, out Vector3 forward);
            _pullTarget = eye + ray * (Dot(_pullPoint - eye, forward) / Dot(ray, forward));
            ArchetypeSimulator.Current?.MoveGrab(_pullTarget);
        }

        private void EndPull()
        {
            _pulling = false;
            ArchetypeSimulator.Current?.ReleaseGrab();
        }

        // Pulls from one point of the preview (0..1) to another and holds; null lets go (test hook).
        public string? PullForTest(Vector2? from, Vector2 to)
        {
            _heldByHook = from is not null;
            if (from is not { } start || ArchetypeSimulator.Current is not { } simulator)
            {
                EndPull();
                return null;
            }
            string? name = Pull(simulator, _lastSize, new Vector2(start.x * _lastSize.x, start.y * _lastSize.y))?.Name;
            if (name is not null)
                PullTo(_lastSize, new Vector2(to.x * _lastSize.x, to.y * _lastSize.y));
            return name;
        }
    }
}
