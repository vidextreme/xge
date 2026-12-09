// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.imui;
using xg.math;

namespace xg.editor
{
    // FloatCurve fields: a foldout with a preview of the curve, then the wrap modes, one row per key
    // (time, value, in and out tangents) and Add Key / Smooth / Linear. A null field offers Create Curve.
    [CustomPropertyDrawer(typeof(FloatCurve))]
    public sealed class FloatCurveDrawer : PropertyDrawer
    {
        private const float PreviewHeight = 64.0f;
        private const int Samples = 96;

        private static readonly string[] _wrapNames = Enum.GetNames<CurveWrapMode>();

        private bool _open;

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
            DrawPreview(curve);
            if (!_open)
                return;

            bool changed = false;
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

        private static void DrawPreview(FloatCurve curve)
        {
            using var canvas = Gui.Canvas("##curve", new Vector2(0.0f, PreviewHeight));
            Vector2 size = canvas.Size;
            if (size.x <= 2.0f)
                return;
            Painter draw = canvas.Draw;
            draw.RectFilled(new Rect(Vector2.Zero(), size), Style.Color(StyleColor.ViewportBg), 3.0f);
            draw.Rect(new Rect(Vector2.Zero(), size), Style.Color(StyleColor.Outline), 3.0f);
            if (curve.Count == 0)
                return;

            float t0 = curve.StartTime, t1 = curve.EndTime;
            if (t1 - t0 < 1e-5f)
            {
                t0 -= 0.5f;
                t1 += 0.5f;
            }

            Span<float> values = stackalloc float[Samples + 1];
            float lo = float.MaxValue, hi = float.MinValue;
            for (int i = 0; i <= Samples; ++i)
            {
                float value = curve.Evaluate(t0 + (t1 - t0) * i / Samples);
                values[i] = value;
                if (float.IsFinite(value))
                {
                    lo = MathF.Min(lo, value);
                    hi = MathF.Max(hi, value);
                }
            }
            if (lo > hi)
                return;
            if (hi - lo < 1e-5f)
            {
                lo -= 0.5f;
                hi += 0.5f;
            }

            const float pad = 6.0f;
            float width = size.x - pad * 2.0f, height = size.y - pad * 2.0f;
            Vector2 ToCanvas(float time, float value) => new(
                pad + (time - t0) / (t1 - t0) * width,
                pad + (1.0f - (value - lo) / (hi - lo)) * height);

            if (lo < 0.0f && hi > 0.0f)
            {
                float zero = ToCanvas(t0, 0.0f).y;
                draw.Line(new Vector2(pad, zero), new Vector2(size.x - pad, zero), Style.Color(StyleColor.Grid));
            }

            Span<Vector2> points = stackalloc Vector2[Samples + 1];
            for (int i = 0; i <= Samples; ++i)
                points[i] = ToCanvas(t0 + (t1 - t0) * i / Samples, float.IsFinite(values[i]) ? values[i] : lo);
            draw.Polyline(points, Style.Color(StyleColor.Accent), false, 1.5f);

            Color32 keyColor = Style.Color(StyleColor.Text);
            foreach (CurveKey key in curve.Keys)
                draw.CircleFilled(ToCanvas(key.time, key.value), 3.0f, keyColor);

            if ((canvas.Interaction & Result.Hovered) != 0)
                Gui.Tooltip($"time {curve.StartTime:0.###} .. {curve.EndTime:0.###}, value {lo:0.###} .. {hi:0.###}");
        }
    }
}
