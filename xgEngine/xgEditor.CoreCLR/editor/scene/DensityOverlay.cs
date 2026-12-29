// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using System.IO;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The Density Analysis of a Scene or Game view: boxes around the objects whose texture is too dense with the rest dimmed, a
    // chart of texels per pixel over distance, and the list of textures with the size that would fit.
    internal sealed unsafe class DensityOverlay
    {
        private const float Inset = 8.0f;
        private const float ChartWidth = 300.0f;
        private const float ChartHeight = 116.0f;
        private const float ListWidth = 318.0f;
        private const float HeaderHeight = 24.0f;
        private const float RowHeight = 16.0f;
        private const int MostRows = 6;
        private const int MostBoxes = 100;

        private static readonly Color32 _card = new(18, 19, 22, 235);
        private static readonly Color32 _dim = new(14, 15, 18, 130);
        private static readonly Color32 _yellow = new(244, 190, 60, 255);
        private static readonly Color32 _red = new(240, 84, 64, 255);
        private static readonly Color32 _line = new(98, 146, 220, 255);
        private static readonly Color32 _band = new(60, 100, 170, 90);
        private static readonly Color32 _dark = new(20, 20, 22, 255);
        private static readonly Color32 _fits = new(120, 205, 120, 255);

        private SceneViews.DensityItem[] _items = new SceneViews.DensityItem[256];
        private DensityAnalysis? _analysis;
        private readonly Dictionary<ulong, (string File, long Bytes)> _textures = new();
        private ulong _view;
        private ulong _frame;
        // The object under the mouse, by its place in the analysis of the last frame.
        private DensityObject? _hovered;

        public void Clear()
        {
            _analysis = null;
            _hovered = null;
            _frame = 0;
            _textures.Clear();
        }

        public void Update(ulong view, DensityReference reference, float target)
        {
            SceneViews.DensityInfo info = new() { Size = (uint)sizeof(SceneViews.DensityInfo) };
            uint count = GetItems(view, ref info);
            if (count > _items.Length)
            {
                Array.Resize(ref _items, (int)count + 64);
                count = Math.Min(GetItems(view, ref info), (uint)_items.Length);
            }
            if (info.Frame == 0)
            {
                if (view != _view)
                    Clear();
                _view = view;
                return;
            }
            if (_analysis is not null && view == _view && info.Frame == _frame && _analysis.Reference == reference && _analysis.Target == target)
                return;
            (_view, _frame) = (view, info.Frame);
            uint[] slots = new uint[count];
            ulong[] owners = new ulong[count];
            for (int i = 0; i < slots.Length; ++i)
                slots[i] = _items[i].Slot;
            MeshRenderer.GetDrawOwners(slots, owners);
            DensitySample[] samples = new DensitySample[count];
            for (int i = 0; i < samples.Length; ++i)
            {
                ref readonly SceneViews.DensityItem item = ref _items[i];
                samples[i] = new DensitySample
                {
                    Owner = owners[i], Slot = item.Slot, Texture = item.Texture, Width = item.Width, Height = item.Height, Samples = (int)item.Samples,
                    TexelsPerMetre = item.TexelsPerMetre, Distance = item.Distance, Left = item.Left, Top = item.Top, Right = item.Right, Bottom = item.Bottom,
                };
            }
            DensityObject? before = _hovered;
            _analysis = DensityAnalysis.Of(samples, reference, target, info.MetresPerPixel, info.Orthographic != 0);
            _hovered = before is null ? null : _analysis.Objects.FirstOrDefault(o => Same(o, before));
        }

        private uint GetItems(ulong view, ref SceneViews.DensityInfo info)
        {
            fixed (SceneViews.DensityInfo* i = &info)
            fixed (SceneViews.DensityItem* items = _items)
                return SceneViews.GetDensity(view, i, items, (uint)_items.Length);
        }

        private static bool Same(DensityObject a, DensityObject b) =>
            a.Measured.Owner == b.Measured.Owner && a.Measured.Texture == b.Measured.Texture && (a.Measured.Owner != 0 || a.Measured.Slot == b.Measured.Slot);

        // chartBottom, listBottom: where the cards end. select: a click on a box selects its actor. hovered: the mouse is over the view.
        public void Draw(Painter draw, Rect rect, float chartBottom, float listBottom, bool select, bool hovered)
        {
            if (_analysis is not { } analysis)
            {
                DrawNote(draw, rect, listBottom, "Measuring the texture density...");
                return;
            }
            if (analysis.Objects.Count == 0)
            {
                _hovered = null;
                DrawNote(draw, rect, listBottom, "Nothing to measure: the materials in view have no textures");
                return;
            }
            int rows = Math.Min(analysis.Textures.Count, MostRows);
            float listHeight = HeaderHeight + rows * RowHeight + (analysis.Textures.Count > MostRows ? RowHeight : 0.0f) + (rows > 0 ? 6.0f : 2.0f);
            float listWidth = MathF.Min(ListWidth, rect.Width - Inset * 2.0f);
            Rect list = Rect.FromXYWH(rect.max.x - Inset - listWidth, listBottom - listHeight, listWidth, listHeight);
            float chartWidth = MathF.Min(ChartWidth, rect.Width - Inset * 2.0f);
            Rect chart = Rect.FromXYWH(rect.min.x + Inset, chartBottom - ChartHeight, chartWidth, ChartHeight);
            if (chart.max.x + Inset > list.min.x)
                chart = Rect.FromXYWH(chart.min.x, MathF.Min(chart.min.y, list.min.y - Inset - ChartHeight), chartWidth, ChartHeight);
            bool showChart = chart.min.y >= rect.min.y + 40.0f;

            Vector2 mouse = Gui.MousePosition;
            bool onCard = Contains(list, mouse) || (showChart && Contains(chart, mouse));
            DensityObject? next = null;
            draw.PushClip(rect);
            DrawBoxes(draw, rect, analysis, mouse, select, hovered && !onCard, !onCard, ref next);
            draw.PopClip();
            if (showChart)
            {
                DrawChart(draw, chart, analysis);
                Gui.HitArea("##density_chart", chart);
            }
            DrawList(draw, list, analysis, rows, ref next);
            _hovered = next;
            if (next is not null && analysis.Textures.FirstOrDefault(t => t.Texture == next.Measured.Texture) is { } texture)
                DrawHover(draw, rect, analysis, texture, next, chart, showChart, list);
        }

        private static bool Contains(Rect rect, Vector2 at) => at.x >= rect.min.x && at.x < rect.max.x && at.y >= rect.min.y && at.y < rect.max.y;

        private static Color32 ColorOf(float factor) => factor >= DensityAnalysis.HighFrom ? _red : _yellow;

        private static string Times(float factor) => "x" + factor.ToString(factor < 10.0f ? "0.0" : "0", CultureInfo.InvariantCulture);

        private static string Metres(float distance) => distance.ToString(distance < 10.0f ? "0.#" : "0", CultureInfo.InvariantCulture) + " m";

        private static string Count(float value) => value.ToString(value < 10.0f ? "0.#" : "0", CultureInfo.InvariantCulture);

        private static string SizeOf(int width, int height) => width == height ? width.ToString(CultureInfo.InvariantCulture) : $"{width}x{height}";

        private static Rect BoxOf(Rect rect, in DensitySample sample) => new(
            new Vector2(MathF.Round(rect.min.x + sample.Left * rect.Width) - 1.0f, MathF.Round(rect.min.y + sample.Top * rect.Height) - 1.0f),
            new Vector2(MathF.Round(rect.min.x + sample.Right * rect.Width) + 1.0f, MathF.Round(rect.min.y + sample.Bottom * rect.Height) + 1.0f));

        private void DrawBoxes(Painter draw, Rect rect, DensityAnalysis analysis, Vector2 mouse, bool select, bool hover, bool clickable, ref DensityObject? hovered)
        {
            List<(DensityTexture Texture, DensityObject Object, Rect Box)> boxes = new();
            foreach (DensityTexture texture in analysis.Textures)
                foreach (DensityObject item in texture.Objects)
                    if (boxes.Count < MostBoxes)
                        boxes.Add((texture, item, BoxOf(rect, item.Measured)));
            if (boxes.Count == 0)
                return;
            Dim(draw, rect, boxes.Select(b => b.Box).ToList());

            float smallest = float.MaxValue;
            for (int i = boxes.Count - 1; i >= 0; --i)
            {
                (DensityTexture texture, DensityObject item, Rect box) = boxes[i];
                bool worst = ReferenceEquals(item, texture.Worst);
                bool marked = _hovered is not null && Same(_hovered, item);
                Color32 color = ColorOf(texture.Worst.Factor);
                draw.Rect(box, color, 0.0f, marked ? 2.5f : worst ? 1.5f : 1.0f);
                string text = worst ? $"{texture.Number}  {Times(item.Factor)}" : texture.Number.ToString(CultureInfo.InvariantCulture);
                Rect chip;
                using (Gui.Font(FontStyle.Bold))
                {
                    Vector2 size = Gui.MeasureText(text);
                    float x = Math.Clamp(box.min.x, rect.min.x, MathF.Max(rect.max.x - size.x - 8.0f, rect.min.x));
                    chip = Rect.FromXYWH(x, MathF.Max(box.min.y - size.y - 4.0f, rect.min.y), size.x + 8.0f, size.y + 3.0f);
                    draw.RectFilled(chip, color, 2.0f);
                    draw.Text(new Vector2(chip.min.x + 4.0f, chip.min.y + 1.0f), _dark, text);
                }
                string id = $"{item.Measured.Owner}_{item.Measured.Texture}_{(item.Measured.Owner == 0 ? item.Measured.Slot : 0u)}";
                Result hit = Result.None;
                if (clickable && item.Measured.Owner != 0)
                {
                    hit = Gui.HitArea("##density_chip_" + id, chip);
                    if (select)
                        hit |= Gui.HitArea("##density_box_" + id, box);
                    if (hit.Clicked())
                        Selection.Set(new ActorID(item.Measured.Owner));
                }
                float area = box.Width * box.Height;
                bool over = hit.Hovered() || (hover && (Contains(box, mouse) || Contains(chip, mouse)));
                if (over && area < smallest)
                    (hovered, smallest) = (item, area);
            }
        }

        // Darkens the view outside the boxes.
        private static void Dim(Painter draw, Rect rect, List<Rect> boxes)
        {
            List<float> edges = new() { rect.min.y, rect.max.y };
            foreach (Rect box in boxes)
            {
                edges.Add(Math.Clamp(box.min.y, rect.min.y, rect.max.y));
                edges.Add(Math.Clamp(box.max.y, rect.min.y, rect.max.y));
            }
            edges.Sort();
            boxes.Sort((a, b) => a.min.x.CompareTo(b.min.x));
            for (int i = 0; i + 1 < edges.Count; ++i)
            {
                (float top, float bottom) = (edges[i], edges[i + 1]);
                if (bottom - top < 0.5f)
                    continue;
                float x = rect.min.x;
                foreach (Rect box in boxes)
                {
                    if (box.min.y > top || box.max.y < bottom)
                        continue;
                    if (box.min.x > x)
                        draw.RectFilled(new Rect(new Vector2(x, top), new Vector2(MathF.Min(box.min.x, rect.max.x), bottom)), _dim);
                    x = MathF.Max(x, box.max.x);
                }
                if (x < rect.max.x)
                    draw.RectFilled(new Rect(new Vector2(x, top), new Vector2(rect.max.x, bottom)), _dim);
            }
        }

        // Texels per pixel over distance on a scale of powers of four: the reference with a band from half to twice of it, a dot per
        // object and a numbered one per texture that is too dense.
        private static void DrawChart(Painter draw, Rect area, DensityAnalysis analysis)
        {
            draw.RectFilled(area, _card, 4.0f);
            Color32 dim = Style.Color(StyleColor.TextDim);
            using (Gui.Font(FontStyle.Bold))
                draw.Text(new Vector2(area.min.x + 8.0f, area.min.y + 5.0f), Style.Color(StyleColor.Text), "Texels per pixel");
            string reference = analysis.Reference == DensityReference.Target ? $"Target {analysis.Target.ToString("0", CultureInfo.InvariantCulture)} per metre" : "Usual at the distance";
            draw.Text(new Vector2(area.max.x - 8.0f - Gui.MeasureText(reference).x, area.min.y + 5.0f), _line, reference);

            float text = Gui.MeasureText("0").y;
            Rect plot = new(new Vector2(area.min.x + 38.0f, area.min.y + 30.0f), new Vector2(area.max.x - 10.0f, area.max.y - text - 7.0f));
            float farthest = analysis.Objects.Max(o => o.Measured.Distance) * 1.08f;
            float start = farthest * 0.02f;
            const int Steps = 48;
            Span<float> usual = stackalloc float[Steps + 1];
            float low = float.MaxValue, high = 0.0f;
            for (int i = 0; i <= Steps; ++i)
            {
                float distance = start + (farthest - start) * i / Steps;
                float density = analysis.Reference == DensityReference.Target ? analysis.Target : analysis.Usual(distance);
                usual[i] = analysis.TexelsPerPixel(density, distance);
            }
            foreach (DensityObject item in analysis.Objects)
            {
                float value = analysis.TexelsPerPixel(item.Measured.TexelsPerMetre, item.Measured.Distance);
                (low, high) = (MathF.Min(low, value), MathF.Max(high, value));
                if (item.Reference > 0.0f)
                {
                    float line = analysis.TexelsPerPixel(item.Reference, item.Measured.Distance);
                    (low, high) = (MathF.Min(low, line * 0.5f), MathF.Max(high, line * 2.0f));
                }
            }
            int bottom = (int)MathF.Floor(MathF.Log2(low) * 0.5f), top = Math.Max((int)MathF.Ceiling(MathF.Log2(high) * 0.5f), bottom + 1);
            float Y(float value) => Math.Clamp(plot.max.y - (MathF.Log2(MathF.Max(value, 1e-6f)) * 0.5f - bottom) / (top - bottom) * plot.Height, plot.min.y, plot.max.y);
            float X(float distance) => plot.min.x + distance / farthest * plot.Width;
            int every = Math.Max((top - bottom + 3) / 4, 1);
            for (int tick = bottom; tick <= top; tick += every)
            {
                float y = Y(MathF.Pow(4.0f, tick));
                draw.Line(new Vector2(plot.min.x, y), new Vector2(plot.max.x, y), new Color32(255, 255, 255, 22));
                string label = tick >= 0 ? MathF.Pow(4.0f, tick).ToString("0", CultureInfo.InvariantCulture) : "1/" + MathF.Pow(4.0f, -tick).ToString("0", CultureInfo.InvariantCulture);
                draw.Text(new Vector2(plot.min.x - 6.0f - Gui.MeasureText(label).x, y - text * 0.5f), dim, label);
            }
            float step = MathF.Pow(10.0f, MathF.Floor(MathF.Log10(farthest)));
            step *= farthest / step >= 5.0f ? 2.0f : farthest / step >= 2.5f ? 1.0f : 0.5f;
            for (float distance = step; distance < farthest; distance += step)
            {
                string label = Metres(distance);
                float x = X(distance) - Gui.MeasureText(label).x * 0.5f;
                if (x + Gui.MeasureText(label).x <= area.max.x - 4.0f)
                    draw.Text(new Vector2(x, plot.max.y + 3.0f), dim, label);
            }
            for (int i = 0; i < Steps; ++i)
            {
                if (usual[i] <= 0.0f || usual[i + 1] <= 0.0f)
                    continue;
                float x0 = X(start + (farthest - start) * i / Steps), x1 = X(start + (farthest - start) * (i + 1) / Steps);
                Vector2 a = new(x0, Y(usual[i] * 2.0f)), b = new(x1, Y(usual[i + 1] * 2.0f)), c = new(x1, Y(usual[i + 1] * 0.5f)), d = new(x0, Y(usual[i] * 0.5f));
                draw.TriangleFilled(a, b, c, _band);
                draw.TriangleFilled(a, c, d, _band);
            }
            for (int i = 0; i < Steps; ++i)
                if (usual[i] > 0.0f && usual[i + 1] > 0.0f)
                    draw.Line(new Vector2(X(start + (farthest - start) * i / Steps), Y(usual[i])), new Vector2(X(start + (farthest - start) * (i + 1) / Steps), Y(usual[i + 1])), _line, 1.0f);
            Vector2 At(DensityObject item) => new(X(item.Measured.Distance), Y(analysis.TexelsPerPixel(item.Measured.TexelsPerMetre, item.Measured.Distance)));
            foreach (DensityObject item in analysis.Objects)
                draw.CircleFilled(At(item), 1.6f, new Color32(200, 204, 212, 220));
            for (int i = Math.Min(analysis.Textures.Count, MostRows) - 1; i >= 0; --i)
                DrawNumber(draw, At(analysis.Textures[i].Worst), analysis.Textures[i]);
        }

        private static void DrawNumber(Painter draw, Vector2 at, DensityTexture texture)
        {
            string number = texture.Number.ToString(CultureInfo.InvariantCulture);
            draw.CircleFilled(at, 7.0f, ColorOf(texture.Worst.Factor));
            using (Gui.Font(FontStyle.Bold))
            {
                Vector2 size = Gui.MeasureText(number);
                draw.Text(new Vector2(MathF.Round(at.x - size.x * 0.5f), MathF.Round(at.y - size.y * 0.5f)), _dark, number);
            }
        }

        private void DrawList(Painter draw, Rect area, DensityAnalysis analysis, int rows, ref DensityObject? hovered)
        {
            Gui.HitArea("##density_list", area);
            draw.RectFilled(area, _card, 4.0f);
            Color32 dim = Style.Color(StyleColor.TextDim);
            float y = area.min.y + 5.0f;
            int count = analysis.Textures.Count;
            string title = count == 1 ? "1 texture too dense" : count > 0 ? $"{count} textures too dense"
                : analysis.Unknown == analysis.Objects.Count ? "Too few textured surfaces to compare" : "No texture is too dense";
            using (Gui.Font(FontStyle.Bold))
                draw.Text(new Vector2(area.min.x + 8.0f, y), Style.Color(StyleColor.Text), title);
            long saved = 0;
            foreach (DensityTexture texture in analysis.Textures)
            {
                long bytes = InfoOf(texture).Bytes;
                saved += bytes - (long)(bytes * ((double)texture.FitWidth * texture.FitHeight / ((double)texture.Width * texture.Height)));
            }
            if (saved > 0)
            {
                double megabytes = saved / (1024.0 * 1024.0);
                string save = megabytes < 0.1 ? "under 0.1 MB to save" : $"about {megabytes.ToString(megabytes < 10.0 ? "0.#" : "0", CultureInfo.InvariantCulture)} MB to save";
                draw.Text(new Vector2(area.max.x - 8.0f - Gui.MeasureText(save).x, y), dim, save);
            }
            y = area.min.y + HeaderHeight;
            for (int i = 0; i < rows; ++i, y += RowHeight)
            {
                DensityTexture texture = analysis.Textures[i];
                DensityObject worst = texture.Worst;
                Rect row = new(new Vector2(area.min.x + 4.0f, y), new Vector2(area.max.x - 4.0f, y + RowHeight));
                Result hit = Gui.HitArea("##density_row_" + i, row);
                if (hit.Hovered())
                    hovered = worst;
                if (hit.Clicked() && worst.Measured.Owner != 0)
                    Selection.Set(new ActorID(worst.Measured.Owner));
                if (hit.Hovered() || (_hovered is not null && _hovered.Measured.Texture == texture.Texture))
                    draw.RectFilled(row, new Color32(60, 100, 170, 130), 2.0f);
                DrawNumber(draw, new Vector2(row.min.x + 11.0f, y + RowHeight * 0.5f), texture);
                float line = MathF.Round(y + (RowHeight - Gui.MeasureText("A").y) * 0.5f);
                float right = row.max.x - 6.0f;
                string size = texture.Fits ? $"{SizeOf(texture.Width, texture.Height)} to {SizeOf(texture.FitWidth, texture.FitHeight)}" : $"{SizeOf(texture.Width, texture.Height)}, keep";
                draw.Text(new Vector2(right - Gui.MeasureText(size).x, line), Style.Color(StyleColor.Text), size);
                float columns = area.min.x + area.Width * 0.43f;
                using (Gui.Font(FontStyle.Bold))
                    draw.Text(new Vector2(columns, line), ColorOf(worst.Factor), Times(worst.Factor));
                draw.Text(new Vector2(columns + 40.0f, line), dim, Metres(worst.Measured.Distance));
                draw.PushClip(new Rect(row.min, new Vector2(columns - 6.0f, row.max.y)));
                draw.Text(new Vector2(row.min.x + 24.0f, line), Style.Color(StyleColor.Text), NameOf(worst, texture));
                draw.PopClip();
            }
            if (count > rows)
                draw.Text(new Vector2(area.min.x + 28.0f, y), dim, $"and {count - rows} more");
        }

        private void DrawHover(Painter draw, Rect rect, DensityAnalysis analysis, DensityTexture texture, DensityObject item, Rect chart, bool showChart, Rect list)
        {
            float distance = item.Measured.Distance;
            string reference = analysis.Reference == DensityReference.Target ? "target" : "usual";
            string name = NameOf(item, texture);
            (string Text, Color32 Color)[] lines =
            {
                ($"{InfoOf(texture).File}, {texture.Width} x {texture.Height}", Style.Color(StyleColor.TextDim)),
                ($"{Count(item.Measured.TexelsPerMetre)} per metre, {reference} {Count(item.Reference)}", Style.Color(StyleColor.Text)),
                ($"{Count(analysis.TexelsPerPixel(item.Measured.TexelsPerMetre, distance))} per pixel, {reference} {Count(analysis.TexelsPerPixel(item.Reference, distance))}", Style.Color(StyleColor.TextDim)),
                texture.Fits ? ($"{texture.FitWidth} x {texture.FitHeight} would fit", _fits) : ("Another object in view needs this size", Style.Color(StyleColor.TextDim)),
            };
            float line = Gui.MeasureText("A").y + 2.0f;
            float width = lines.Max(l => Gui.MeasureText(l.Text).x);
            using (Gui.Font(FontStyle.Bold))
                width = MathF.Max(width, Gui.MeasureText(name).x);
            Vector2 size = new(width + 16.0f, line * (lines.Length + 1) + 10.0f);
            Rect box = BoxOf(rect, item.Measured);
            Rect Place(float x, float y) => Rect.FromXYWH(Math.Clamp(x, rect.min.x + 4.0f, MathF.Max(rect.max.x - size.x - 4.0f, rect.min.x + 4.0f)),
                Math.Clamp(y, rect.min.y + 4.0f, MathF.Max(rect.max.y - size.y - 4.0f, rect.min.y + 4.0f)), size.x, size.y);
            static float Overlap(Rect a, Rect b) => MathF.Max(MathF.Min(a.max.x, b.max.x) - MathF.Max(a.min.x, b.min.x), 0.0f) * MathF.Max(MathF.Min(a.max.y, b.max.y) - MathF.Max(a.min.y, b.min.y), 0.0f);
            Rect card = new[] { Place(box.max.x + 10.0f, box.min.y), Place(box.min.x - size.x - 10.0f, box.min.y), Place(box.min.x, box.max.y + 10.0f), Place(box.min.x, box.min.y - size.y - 24.0f) }
                .MinBy(r => Overlap(r, box) + Overlap(r, list) + (showChart ? Overlap(r, chart) : 0.0f));
            draw.RectFilled(card, new Color32(28, 30, 35, 245), 4.0f);
            draw.Rect(card, new Color32(255, 255, 255, 60), 4.0f);
            Vector2 at = new(card.min.x + 8.0f, card.min.y + 5.0f);
            using (Gui.Font(FontStyle.Bold))
                draw.Text(at, Style.Color(StyleColor.Text), name);
            foreach ((string text, Color32 color) in lines)
            {
                at.y += line;
                draw.Text(at, color, text);
            }
        }

        private static void DrawNote(Painter draw, Rect rect, float bottom, string text)
        {
            Vector2 size = Gui.MeasureText(text);
            Rect area = Rect.FromXYWH(rect.max.x - Inset - size.x - 16.0f, bottom - size.y - 10.0f, size.x + 16.0f, size.y + 10.0f);
            draw.RectFilled(area, _card, 4.0f);
            draw.Text(new Vector2(area.min.x + 8.0f, area.min.y + 5.0f), Style.Color(StyleColor.TextDim), text);
        }

        private string NameOf(DensityObject item, DensityTexture texture) =>
            item.Measured.Owner != 0 ? ActorTree.GetName(new ActorID(item.Measured.Owner)) : InfoOf(texture).File;

        // The file a texture comes from and its size in memory.
        private (string File, long Bytes) InfoOf(DensityTexture texture)
        {
            if (_textures.TryGetValue(texture.Texture, out var known))
                return known;
            (string File, long Bytes) info = ("Runtime texture", (long)texture.Width * texture.Height * 4);
            if (Resources.FindTexture(texture.Texture, out ResourceID id, out TextureInfo data))
            {
                double bytes = (double)data.Width * data.Height * (data.Format switch { TextureFormat.BC1 or TextureFormat.BC4 => 0.5, TextureFormat.BC3 or TextureFormat.BC5 => 1.0, _ => 4.0 });
                string? path = ProjectService.Assets?.PathOf(id.File.ToString());
                info = (path is null ? "Texture" : Path.GetFileName(path), (long)(data.MipCount > 1 ? bytes * 4.0 / 3.0 : bytes));
            }
            _textures[texture.Texture] = info;
            return info;
        }

        // One line for the log (XG_UI_TEST_VIEW_DEBUG).
        public string Describe()
        {
            if (_analysis is not { } analysis)
                return "not measured yet";
            string textures = string.Join("; ", analysis.Textures.Select(t =>
                $"{t.Number} {NameOf(t.Worst, t)} ({InfoOf(t).File}) {Times(t.Worst.Factor)} at {Metres(t.Worst.Measured.Distance)} on {t.Objects.Count}, {SizeOf(t.Width, t.Height)} to {SizeOf(t.FitWidth, t.FitHeight)}"));
            string objects = string.Join(", ", analysis.Objects.Take(12).Select(o => $"{o.Measured.Owner}:{Count(o.Measured.TexelsPerMetre)}"));
            return $"{analysis.Reference}, {analysis.Objects.Count} objects ({objects}), {analysis.Unknown} without neighbours, too dense: {(textures.Length > 0 ? textures : "none")}";
        }
    }
}
