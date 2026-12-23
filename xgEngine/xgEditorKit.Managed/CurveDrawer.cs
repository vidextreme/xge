// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.imui;
using xg.math;

namespace xg.editor
{
    // FloatCurve fields: a foldout with a preview of the curve, then the wrap modes, one row per key
    // (time, value, in and out tangents) and Add Key / Smooth / Linear. A null field offers Create Curve.
    // In the preview, keys are handles dragged with the left button (time and value), and a right-click opens
    // CurveContextMenu: Add Key on empty space, Remove Key and the key's tangent choices on a key.
    // Hook: XG_UI_TEST_CURVE=drag=<key>,<time>,<value> | menu=<key> | menu=empty (60 draws after the plot shows).
    [CustomPropertyDrawer(typeof(FloatCurve))]
    public sealed class FloatCurveDrawer : PropertyDrawer
    {
        private const float PreviewHeight = 104.0f;
        private const float AxisHeight = 15.0f;
        private const float LabelSize = 11.0f;
        private const int Samples = 96;
        private const float Pad = 6.0f;
        private const float HandleRadius = 7.0f;
        private const int TestFrame = 60;

        private static readonly string[] _wrapNames = Enum.GetNames<CurveWrapMode>();
        private static readonly string? _test = Environment.GetEnvironmentVariable("XG_UI_TEST_CURVE");
        private static bool _testDone;

        private readonly ContextMenuHost _menu = new("##curve_menu");
        private bool _open;
        private int _hoverKey = -1;
        private int _dragKey = -1;
        private bool _testDrag;
        private int _testFrames;
        private PlotRange _dragRange;
        private Action<FloatCurve>? _pending;

        private struct PlotRange
        {
            public float T0, T1, Lo, Hi;
        }

        // What CurveContextMenu was opened on: a key (Key >= 0) or empty space at Time, Value.
        public sealed record MenuTarget(FloatCurveDrawer Drawer, int Key, float Time, float Value)
        {
            public void Edit(Action<FloatCurve> edit) => Drawer._pending = edit;
        }

        public override void OnGUI(SerializedProperty property, string label)
        {
            if (property.Value is not FloatCurve curve)
            {
                Gui.PropertyLabel(label, "None");
                if (Gui.Button("Create Curve"))
                    property.Value = FloatCurve.Linear(0.0f, 0.0f, 1.0f, 1.0f);
                return;
            }

            Gui.Foldout($"{label}  ({curve.Count} keys)", ref _open);
            bool changed = DrawPreview(curve);
            _pending = null;
            _menu.OnGUI();
            if (_pending is { } edit)
            {
                _pending = null;
                edit(curve);
                changed = true;
            }
            if (!_open)
            {
                if (changed)
                    property.Value = curve;
                return;
            }

            using (Gui.Horizontal(0.0f))
            {
                Gui.Space(14.0f);
                using (Gui.Vertical())
                {
                    int pre = (int)curve.preWrap;
                    if (Gui.Combo("Pre Wrap", ref pre, _wrapNames))
                    {
                        curve.preWrap = (CurveWrapMode)pre;
                        changed = true;
                    }
                    int post = (int)curve.postWrap;
                    if (Gui.Combo("Post Wrap", ref post, _wrapNames))
                    {
                        curve.postWrap = (CurveWrapMode)post;
                        changed = true;
                    }

                    changed |= DrawKeys(curve);

                    using (Gui.Horizontal())
                    {
                        if (Gui.Button("Add Key"))
                        {
                            float time = curve.Count > 0 ? curve.EndTime + 1.0f : 0.0f;
                            curve.AddKey(time, curve.Count > 0 ? curve.Evaluate(curve.EndTime) : 0.0f);
                            changed = true;
                        }
                        if (Gui.Button("Smooth"))
                        {
                            curve.SmoothTangents();
                            changed = true;
                        }
                        Gui.Tooltip("Sets every tangent from the neighbouring keys (Catmull-Rom).");
                        if (Gui.Button("Linear"))
                        {
                            curve.LinearTangents();
                            changed = true;
                        }
                        Gui.Tooltip("Points every tangent straight at the neighbouring keys.");
                    }
                }
            }

            if (changed)
                property.Value = curve;
        }

        private static bool DrawKeys(FloatCurve curve)
        {
            Span<float> v = stackalloc float[4];
            NumberFieldStyle style = new() { NotchTags = "t,v,in,out" };
            for (int i = 0; i < curve.Count; ++i)
            {
                using (Gui.Id(i))
                using (Gui.Horizontal(4.0f))
                {
                    if (Gui.IconButton("##remove", Icon.Trash, 0.0f, Style.Color(StyleColor.Icon)))
                    {
                        curve.RemoveKey(i);
                        return true;
                    }
                    Gui.Tooltip("Remove this key");
                    using (Gui.Vertical())
                    {
                        CurveKey key = curve[i];
                        v[0] = key.time;
                        v[1] = key.value;
                        v[2] = key.inTangent;
                        v[3] = key.outTangent;
                        if (Gui.Field($"Key {i}", v, style))
                        {
                            curve.MoveKey(i, new CurveKey(v[0], v[1], v[2], v[3]));
                            return true;
                        }
                    }
                }
            }
            return false;
        }

        private static PlotRange RangeOf(FloatCurve curve, Span<float> values)
        {
            PlotRange range = new() { T0 = 0.0f, T1 = 1.0f, Lo = 0.0f, Hi = 1.0f };
            if (curve.Count == 0)
                return range;
            range.T0 = curve.StartTime;
            range.T1 = curve.EndTime;
            if (range.T1 - range.T0 < 1e-5f)
            {
                range.T0 -= 0.5f;
                range.T1 += 0.5f;
            }
            float lo = float.MaxValue, hi = float.MinValue;
            for (int i = 0; i < values.Length; ++i)
            {
                float value = curve.Evaluate(range.T0 + (range.T1 - range.T0) * i / (values.Length - 1));
                values[i] = value;
                if (float.IsFinite(value))
                {
                    lo = MathF.Min(lo, value);
                    hi = MathF.Max(hi, value);
                }
            }
            foreach (CurveKey key in curve.Keys)
            {
                if (float.IsFinite(key.value))
                {
                    lo = MathF.Min(lo, key.value);
                    hi = MathF.Max(hi, key.value);
                }
            }
            if (lo > hi)
                return range;
            if (hi - lo < 1e-5f)
            {
                lo -= 0.5f;
                hi += 0.5f;
            }
            range.Lo = lo;
            range.Hi = hi;
            return range;
        }

        private bool DrawPreview(FloatCurve curve)
        {
            Vector2 mouseOutside = Gui.MousePosition;
            using var canvas = Gui.Canvas("##curve", new Vector2(0.0f, PreviewHeight));
            Vector2 size = canvas.Size;
            if (size.x <= 2.0f + Pad * 2.0f)
                return false;
            Painter draw = canvas.Draw;
            draw.RectFilled(new Rect(Vector2.Zero(), size), Style.Color(StyleColor.ViewportBg), 3.0f);
            draw.Rect(new Rect(Vector2.Zero(), size), Style.Color(StyleColor.Outline), 3.0f);

            Span<float> values = stackalloc float[Samples + 1];
            PlotRange live = RangeOf(curve, values);
            bool dragging = _dragKey >= 0 && _dragKey < curve.Count;
            PlotRange range = dragging ? _dragRange : live;
            float valueStep = NiceStep(range.Hi - range.Lo, MathF.Max(2.0f, (size.y - Pad - AxisHeight) / 22.0f));
            string valueFormat = StepFormat(valueStep);
            float gutter = 0.0f;
            using (Gui.Font(FontStyle.Default, LabelSize))
            {
                for (float v = MathF.Ceiling(range.Lo / valueStep) * valueStep; v <= range.Hi + valueStep * 1e-3f; v += valueStep)
                    gutter = MathF.Max(gutter, Gui.MeasureText(Label(v, valueStep, valueFormat)).x);
            }
            Rect plot = new(new Vector2(Pad + gutter + 5.0f, Pad), new Vector2(size.x - Pad, size.y - AxisHeight));
            float width = plot.Width, height = plot.Height;
            if (width <= 8.0f || height <= 8.0f)
                return false;
            Vector2 ToCanvas(float time, float value) => new(
                plot.min.x + (time - range.T0) / (range.T1 - range.T0) * width,
                plot.min.y + (1.0f - (value - range.Lo) / (range.Hi - range.Lo)) * height);
            (float time, float value) ToCurve(Vector2 p) => (
                range.T0 + (Math.Clamp(p.x, plot.min.x, plot.max.x) - plot.min.x) / width * (range.T1 - range.T0),
                range.Lo + (1.0f - (Math.Clamp(p.y, plot.min.y, plot.max.y) - plot.min.y) / height) * (range.Hi - range.Lo));

            Vector2 mouse = Gui.MousePosition;
            Vector2 toOutside = new(mouseOutside.x - mouse.x, mouseOutside.y - mouse.y);
            Result interaction = canvas.Interaction;
            bool hovered = interaction.Hovered();
            bool changed = false;

            _hoverKey = -1;
            if (hovered && !dragging)
            {
                float best = HandleRadius * HandleRadius;
                for (int i = 0; i < curve.Count; ++i)
                {
                    Vector2 p = ToCanvas(curve[i].time, curve[i].value);
                    float dx = p.x - mouse.x, dy = p.y - mouse.y;
                    float d = dx * dx + dy * dy;
                    if (d <= best)
                    {
                        best = d;
                        _hoverKey = i;
                    }
                }
            }

            if (_hoverKey >= 0 && interaction.Clicked())
            {
                _dragKey = _hoverKey;
                _dragRange = live;
                range = live;
                dragging = true;
            }
            if (dragging && !_testDrag)
            {
                if ((interaction & Result.Active) != 0)
                {
                    (float time, float value) = ToCurve(mouse);
                    CurveKey key = curve[_dragKey];
                    if (key.time != time || key.value != value)
                    {
                        _dragKey = curve.MoveKey(_dragKey, new CurveKey(time, value, key.inTangent, key.outTangent));
                        changed = true;
                    }
                }
                else
                {
                    _dragKey = -1;
                    dragging = false;
                }
            }

            if ((interaction & Result.RightClicked) != 0)
            {
                MenuTarget target;
                if (_hoverKey >= 0)
                    target = new MenuTarget(this, _hoverKey, curve[_hoverKey].time, curve[_hoverKey].value);
                else
                {
                    (float time, float value) = ToCurve(mouse);
                    target = new MenuTarget(this, -1, time, value);
                }
                _menu.Open(new ContextMenuContext(CurveContextMenu.Source, new object[] { target }, this));
            }

            changed |= RunTestHook(curve, live, toOutside, ToCanvas, ref dragging);

            Color32 text = Style.Color(StyleColor.Text);
            Color32 gridColor = Fade(text, 16);
            Color32 zeroColor = Fade(text, 44);
            Color32 labelColor = Style.Color(StyleColor.TextDim);
            draw.RectFilled(plot, Fade(new Color32(0, 0, 0), 40));
            using (Gui.Font(FontStyle.Default, LabelSize))
            {
                float labelHeight = Gui.MeasureText("0").y;
                for (int k = (int)MathF.Ceiling(range.Lo / valueStep), n = 0; k * valueStep <= range.Hi + valueStep * 1e-3f && n < 64; ++k, ++n)
                {
                    float v = k * valueStep;
                    float y = MathF.Round(ToCanvas(range.T0, v).y) + 0.5f;
                    draw.Line(new Vector2(plot.min.x, y), new Vector2(plot.max.x, y), k == 0 ? zeroColor : gridColor);
                    string label = Label(v, valueStep, valueFormat);
                    float labelWidth = Gui.MeasureText(label).x;
                    draw.Text(new Vector2(plot.min.x - 5.0f - labelWidth, MathF.Round(Math.Clamp(y - labelHeight * 0.5f, 0.0f, size.y - labelHeight))), labelColor, label);
                }

                float timeStep = NiceStep(range.T1 - range.T0, MathF.Max(2.0f, width / 56.0f));
                string timeFormat = StepFormat(timeStep);
                for (int k = (int)MathF.Ceiling(range.T0 / timeStep), n = 0; k * timeStep <= range.T1 + timeStep * 1e-3f && n < 64; ++k, ++n)
                {
                    float t = k * timeStep;
                    float x = MathF.Round(ToCanvas(t, range.Lo).x) + 0.5f;
                    draw.Line(new Vector2(x, plot.min.y), new Vector2(x, plot.max.y), k == 0 ? zeroColor : gridColor);
                    string label = Label(t, timeStep, timeFormat);
                    float labelWidth = Gui.MeasureText(label).x;
                    draw.Text(new Vector2(MathF.Round(Math.Clamp(x - labelWidth * 0.5f, plot.min.x - 4.0f, size.x - labelWidth - 2.0f)), plot.max.y + 1.0f), labelColor, label);
                }
            }
            draw.Rect(plot, Fade(text, 30));

            int guideKey = dragging ? _dragKey : _hoverKey;
            if (guideKey >= 0 && guideKey < curve.Count)
            {
                Vector2 p = ToCanvas(curve[guideKey].time, curve[guideKey].value);
                Color32 guide = Fade(Style.Color(StyleColor.AccentHover), 90);
                draw.Line(new Vector2(MathF.Round(p.x) + 0.5f, p.y), new Vector2(MathF.Round(p.x) + 0.5f, plot.max.y), guide);
                draw.Line(new Vector2(plot.min.x, MathF.Round(p.y) + 0.5f), new Vector2(p.x, MathF.Round(p.y) + 0.5f), guide);
            }

            if (curve.Count > 0)
            {
                Span<Vector2> points = stackalloc Vector2[Samples + 1];
                for (int i = 0; i <= Samples; ++i)
                {
                    float time = range.T0 + (range.T1 - range.T0) * i / Samples;
                    float value = curve.Evaluate(time);
                    points[i] = ToCanvas(time, float.IsFinite(value) ? value : range.Lo);
                }
                draw.Polyline(points, Style.Color(StyleColor.Accent), false, 1.5f);
            }

            Color32 keyColor = Style.Color(StyleColor.Text);
            Color32 hotColor = Style.Color(StyleColor.AccentHover);
            for (int i = 0; i < curve.Count; ++i)
            {
                Vector2 p = ToCanvas(curve[i].time, curve[i].value);
                if (dragging && i == _dragKey)
                {
                    draw.CircleFilled(p, 5.0f, hotColor);
                    draw.Circle(p, 7.5f, hotColor, 1.5f);
                }
                else if (i == _hoverKey)
                {
                    draw.CircleFilled(p, 4.5f, Style.Color(StyleColor.TextSelected));
                    draw.Circle(p, 7.0f, hotColor, 1.0f);
                }
                else
                    draw.CircleFilled(p, 3.0f, keyColor);
            }

            if (dragging)
            {
                CurveKey key = curve[_dragKey];
                Gui.Tooltip($"Key {_dragKey}: time {key.time:0.###}, value {key.value:0.###}");
            }
            else if (_hoverKey >= 0)
            {
                CurveKey key = curve[_hoverKey];
                Gui.Tooltip($"Key {_hoverKey}: time {key.time:0.###}, value {key.value:0.###}\nDrag to move it; right-click to remove it or set its tangents.");
            }
            else if (hovered)
                Gui.Tooltip($"time {range.T0:0.###} .. {range.T1:0.###}, value {range.Lo:0.###} .. {range.Hi:0.###}\nRight-click to add a key here.");
            return changed;
        }

        // A 1, 2 or 5 times a power of ten step that splits span into about count parts.
        private static float NiceStep(float span, float count)
        {
            if (!(span > 0.0f) || !float.IsFinite(span))
                return 1.0f;
            float raw = span / count;
            float magnitude = MathF.Pow(10.0f, MathF.Floor(MathF.Log10(raw)));
            float n = raw / magnitude;
            return (n < 1.5f ? 1.0f : n < 3.5f ? 2.0f : n < 7.5f ? 5.0f : 10.0f) * magnitude;
        }

        private static string StepFormat(float step) => "F" + Math.Clamp((int)-MathF.Floor(MathF.Log10(step) + 1e-4f), 0, 6);

        private static string Label(float value, float step, string format) =>
            MathF.Abs(value) < step * 1e-3f ? "0" : value.ToString(format, System.Globalization.CultureInfo.InvariantCulture);

        private static Color32 Fade(Color32 color, byte alpha) => new(color.r, color.g, color.b, alpha);

        private bool RunTestHook(FloatCurve curve, PlotRange live, Vector2 toOutside, Func<float, float, Vector2> toCanvas, ref bool dragging)
        {
            if (_test is null || _testDone || ++_testFrames < TestFrame)
                return false;
            _testDone = true;
            string[] parts = _test.Split('=', 2);
            string verb = parts[0].Trim().ToLowerInvariant();
            string arg = parts.Length > 1 ? parts[1].Trim() : string.Empty;
            if (verb == "drag")
            {
                string[] v = arg.Split(',');
                if (v.Length < 3 || !int.TryParse(v[0], out int index) || index < 0 || index >= curve.Count
                    || !float.TryParse(v[1], System.Globalization.CultureInfo.InvariantCulture, out float time)
                    || !float.TryParse(v[2], System.Globalization.CultureInfo.InvariantCulture, out float value))
                {
                    Debug.LogWarning($"[Curve] XG_UI_TEST_CURVE: bad drag '{arg}'");
                    return false;
                }
                CurveKey key = curve[index];
                _dragRange = live;
                _dragKey = curve.MoveKey(index, new CurveKey(time, value, key.inTangent, key.outTangent));
                _testDrag = true;
                dragging = true;
                Debug.Log($"[Debug] Curve key {index} dragged to time {time:0.###}, value {value:0.###} (now key {_dragKey} of {curve.Count})");
                return true;
            }
            if (verb == "menu")
            {
                MenuTarget target;
                Vector2 at;
                if (int.TryParse(arg, out int index) && index >= 0 && index < curve.Count)
                {
                    target = new MenuTarget(this, index, curve[index].time, curve[index].value);
                    at = toCanvas(target.Time, target.Value);
                    _hoverKey = index;
                }
                else
                {
                    float time = curve.Count > 1 ? (curve[0].time + curve[1].time) * 0.5f : curve.EndTime + 0.5f;
                    float value = curve.Count > 0 ? curve.Evaluate(time) + (live.Hi - live.Lo) * 0.25f : 0.5f;
                    target = new MenuTarget(this, -1, time, value);
                    at = toCanvas(time, value);
                }
                _menu.Open(new ContextMenuContext(CurveContextMenu.Source, new object[] { target }, this),
                    new Vector2(at.x + toOutside.x, at.y + toOutside.y));
                return false;
            }
            Debug.LogWarning($"[Curve] XG_UI_TEST_CURVE: unknown verb '{verb}'");
            return false;
        }
    }

    // The FloatCurve preview's menu: Add Key on empty space; Remove Key and tangent choices on a key.
    public sealed class CurveContextMenu : IContextMenuTool
    {
        public const string Source = "inspector.curve";

        public string ContextMenuGroup => "Curve";

        public ContextMenuTarget? OnContextMenuTarget(ContextMenuContext context) =>
            context.Targets.FirstOrDefault() is not FloatCurveDrawer.MenuTarget target ? null
                : target.Key < 0 ? new ContextMenuTarget(Icon.Wave, "Curve", $"Time {target.Time:0.###}")
                : new ContextMenuTarget(Icon.Wave, $"Key {target.Key + 1}", $"Time {target.Time:0.###}, value {target.Value:0.###}");

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.Usable;

        public ToolUsability OnContextMenu(ContextMenuContext context) =>
            context.Source == Source && context.Targets.Length == 1 && context.Targets[0] is FloatCurveDrawer.MenuTarget
                ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public void OnContextMenuGUI(ContextMenu menu, ContextMenuContext context)
        {
            FloatCurveDrawer.MenuTarget target = (FloatCurveDrawer.MenuTarget)context.Targets[0];
            if (target.Key < 0)
            {
                menu.Item("Add Key", Icon.Plus, () => target.Edit(curve => AddKey(curve, target.Time, target.Value)),
                    tooltip: $"Adds a key at time {target.Time:0.###}, value {target.Value:0.###}");
                return;
            }
            int index = target.Key;
            menu.Item("Remove Key", Icon.Trash, () => target.Edit(curve =>
            {
                if (index < curve.Count)
                    curve.RemoveKey(index);
            }), tooltip: $"Removes key {index} (time {target.Time:0.###}, value {target.Value:0.###})");
            menu.Separator();
            menu.Item("Smooth Tangents", Icon.Sphere, () => target.Edit(curve => SetTangents(curve, index, Curves.SmoothTangents)),
                tooltip: "Sets this key's tangents from its neighbours (Catmull-Rom)");
            menu.Item("Linear Tangents", Icon.Wire, () => target.Edit(curve => SetTangents(curve, index, Curves.LinearTangents)),
                tooltip: "Points this key's tangents straight at its neighbours");
            menu.Item("Flat Tangents", Icon.Rect, () => target.Edit(curve => SetTangents(curve, index, null)),
                tooltip: "Sets this key's tangents to zero");
        }

        private static void AddKey(FloatCurve curve, float time, float value)
        {
            float slope = 0.0f;
            if (curve.Count > 1)
            {
                float e = MathF.Max((curve.EndTime - curve.StartTime) * 1e-3f, 1e-4f);
                slope = (curve.Evaluate(time + e) - curve.Evaluate(time - e)) / (2.0f * e);
                if (!float.IsFinite(slope))
                    slope = 0.0f;
            }
            int index = curve.AddKey(new CurveKey(time, value, slope, slope));
            Debug.Log($"[Debug] Curve added key {index} at time {time:0.###}, value {value:0.###}");
        }

        private delegate void TangentRule(Span<CurveKey> keys);

        private static void SetTangents(FloatCurve curve, int index, TangentRule? rule)
        {
            if (index >= curve.Count)
                return;
            CurveKey[] keys = curve.Keys.ToArray();
            rule?.Invoke(keys);
            CurveKey key = curve[index];
            float inTangent = rule is null ? 0.0f : keys[index].inTangent;
            float outTangent = rule is null ? 0.0f : keys[index].outTangent;
            curve.MoveKey(index, new CurveKey(key.time, key.value, inTangent, outTangent));
        }
    }
}
