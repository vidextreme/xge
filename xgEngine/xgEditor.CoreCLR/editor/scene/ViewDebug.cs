// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Mirrors xg::RenderViewDebugMode.
    public enum ViewDebugMode : uint
    {
        None = 0,
        Lighting = 1,
        Albedo = 2,
        Normals = 3,
        Roughness = 4,
        Overdraw = 5,
        FalseColor = 6,
        Meshlets = 7,
        ShadowCascades = 8,
        AmbientOcclusion = 9,
        Wireframe = 10,
        LitWireframe = 11,
        TextureDensity = 12,
        LitEdges = 13,
    }

    // Which render features a view runs (SceneViews.Stage*): all, or relative to one feature instance.
    public enum ViewFeatureFilter : uint
    {
        All = 0,
        Before = 1,
        After = 2,
        Solo = 3,
        Without = 4,
    }

    // One side of a view's debug settings: the debug view mode and the render feature filter.
    public sealed class ViewDebugSide
    {
        public ViewDebugMode Mode;
        public ViewFeatureFilter Filter;
        // The feature instance the filter is relative to (a RenderFeatureInstanceInfo handle) and its name.
        public ulong Feature;
        public string FeatureName = string.Empty;

        public bool IsDefault => Mode == ViewDebugMode.None && (Filter == ViewFeatureFilter.All || Feature == 0);

        public string Describe()
        {
            string mode = ViewDebug.ModeNames[(int)Mode];
            if (Filter == ViewFeatureFilter.All || Feature == 0)
                return mode;
            return $"{mode}, {ViewDebug.FilterNames[(int)Filter]} {FeatureName}";
        }
    }

    // The debug settings of a Scene or Game view (RenderViewPanel.DebugView): A is the view itself; with Split on, a
    // second view with B's settings shows right of the split line.
    public sealed class ViewDebugOptions
    {
        public readonly ViewDebugSide A = new();
        public readonly ViewDebugSide B = new() { Mode = ViewDebugMode.None, Filter = ViewFeatureFilter.Without };
        public bool Histogram;
        // The ground grid with the axis lines (remembered with the layout).
        public bool Grid = true;
        // Marks the textures with far more texels than their distance needs, compared with DensityReference (both remembered with the
        // layout).
        public bool Density;
        public DensityReference DensityReference;
        public bool Split;
        // With the split on, the popup edits B instead of A.
        public bool EditB;
        // The split line, 0..1 across the view.
        public float SplitPosition = 0.5f;

        public void Save(System.Text.Json.Nodes.JsonObject state)
        {
            state["grid"] = Grid;
            state["density"] = Density;
            state["densityNeighbours"] = DensityReference == DensityReference.Neighbours;
        }

        public void Load(System.Text.Json.Nodes.JsonObject state)
        {
            Grid = LayoutState.Flag(state, "grid", true);
            Density = LayoutState.Flag(state, "density", false);
            DensityReference = LayoutState.Flag(state, "densityNeighbours", false) ? DensityReference.Neighbours : DensityReference.Target;
        }

        public bool Active => !A.IsDefault || Histogram || Density || Split;
    }

    internal static class ViewDebug
    {
        public static readonly string[] ModeNames = { "Lit", "Lighting Only", "Albedo", "Normals", "Roughness", "Overdraw", "False Colour", "Meshlets", "Shadow Cascades", "Ambient Occlusion", "Wireframe", "Lit Wireframe", "Texture Density", "Lit Edges" };
        public static readonly string[] FilterNames = { "All", "Before", "After", "Solo", "Without" };
        private static readonly ViewFeatureFilter[] FilterOrder = { ViewFeatureFilter.All, ViewFeatureFilter.Solo, ViewFeatureFilter.Without, ViewFeatureFilter.Before, ViewFeatureFilter.After };
        private static readonly string[] FilterTips =
        {
            "Run every render feature",
            "Run only the chosen feature",
            "Run every feature but the chosen one",
            "Stop before the chosen feature",
            "Stop after the chosen feature",
        };
        private static readonly string[] ModeTips =
        {
            "The frame as rendered",
            "The lights on a white surface",
            "The surface colour",
            "The surface normals",
            "The surface roughness",
            "How many times each pixel is drawn",
            "Exposure in stops around middle grey",
            "The clusters of triangles that detailed meshes are drawn by, each in its own colour; other meshes show their lighting",
            "The sun shadow cascade each surface uses: 1 green, 2 blue, 3 yellow, 4 red; grey past the shadow distance",
            "The ambient light that corners and gaps leave: white is all of it. Needs Ambient Occlusion in the pipeline",
            "The edges of every triangle, also those behind others",
            "The frame as rendered with the edges of the triangles over it",
            "A coloured grid in place of the textures: each cell is 128 texels of the material's texture, or an eighth of the UV square without one. Even cell sizes mean even density; the arrows point up in the texture",
            "Only the edges of the triangles, in the colours of their materials and lights",
        };

        public const float PopupWidth = 236.0f;
        private const float RowHeight = 22.0f;
        private const float RowGap = 2.0f;
        private const float Inset = 4.0f;

        // The popup body, in the preview menu style: dim headers over toggle rows, radio dots for one choice and square
        // dots for on/off. With the split on, an A Side / B Side switch picks the side Mode and Features edit.
        public static void DrawOptions(ViewDebugOptions options)
        {
            List<RenderFeatureInstanceInfo> features = RenderFeatures.GetInstances();
            if (!options.Split)
                options.EditB = false;
            ViewDebugSide side = options.EditB ? options.B : options.A;
            float headerHeight = Gui.MeasureText("A").y + 6.0f;
            int Grid(int count) => (count + 1) / 2;
            int rows = Grid(ModeNames.Length) + Grid(FilterOrder.Length) + (options.Density ? 4 : 3);
            int headers = 4;
            if (options.Split)
            {
                rows += 1;
                headers += 1;
            }
            if (side.Filter != ViewFeatureFilter.All)
            {
                rows += Math.Max(features.Count, 1);
                headers += 1;
            }
            float height = Inset + headers * headerHeight + rows * (RowHeight + RowGap) + Inset + 2.0f;

            using var canvas = Gui.Canvas("##view_debug_rows", new Vector2(PopupWidth, height));
            Painter draw = canvas.Draw;
            float inner = PopupWidth - Inset * 2.0f;
            float half = (inner - RowGap) * 0.5f;
            float y = Inset;
            void Header(string text)
            {
                using (Gui.Font(FontStyle.Bold))
                    draw.Text(new Vector2(Inset + 2.0f, y + 2.0f), Style.Color(StyleColor.TextDim), text);
                y += headerHeight;
            }
            bool Cell(string id, int index, Icon icon, string label, string tooltip, bool on, ToggleDot dot, bool wide = false)
            {
                float x = wide ? Inset : Inset + (index & 1) * (half + RowGap);
                bool clicked = ToggleButton.Draw(draw, id, Rect.FromXYWH(x, y, wide ? inner : half, RowHeight), icon, null, label, null, tooltip, on, true, dot).Clicked();
                if (wide || (index & 1) == 1)
                    y += RowHeight + RowGap;
                return clicked;
            }
            void EndGrid(int count)
            {
                if ((count & 1) == 1)
                    y += RowHeight + RowGap;
            }

            if (options.Split)
            {
                Header("Edit");
                if (Cell("##debug_side_a", 0, Icon.None, "A Side", "Edit the view left of the split line", !options.EditB, ToggleDot.Radio))
                    options.EditB = false;
                if (Cell("##debug_side_b", 1, Icon.None, "B Side", "Edit the view right of the split line", options.EditB, ToggleDot.Radio))
                    options.EditB = true;
            }
            Header("Mode");
            for (int i = 0; i < ModeNames.Length; ++i)
                if (Cell("##debug_mode_" + i, i, Icon.None, ModeNames[i], ModeTips[i], (int)side.Mode == i, ToggleDot.Radio))
                    side.Mode = (ViewDebugMode)i;
            EndGrid(ModeNames.Length);
            Header("Features");
            for (int i = 0; i < FilterOrder.Length; ++i)
                if (Cell("##debug_filter_" + i, i, Icon.None, FilterNames[(int)FilterOrder[i]], FilterTips[i], side.Filter == FilterOrder[i], ToggleDot.Radio))
                    side.Filter = FilterOrder[i];
            EndGrid(FilterOrder.Length);
            if (side.Filter != ViewFeatureFilter.All)
            {
                Header("Feature");
                if (features.Count == 0)
                {
                    draw.Text(new Vector2(Inset + 8.0f, y + 3.0f), Style.Color(StyleColor.TextDim), "No render features running");
                    y += RowHeight + RowGap;
                }
                if (features.Count > 0 && !features.Any(f => f.Handle == side.Feature))
                {
                    side.Feature = features[0].Handle;
                    side.FeatureName = NameOf(features[0]);
                }
                for (int i = 0; i < features.Count; ++i)
                {
                    if (Cell("##debug_feature_" + i, 0, Icon.Effects, NameOf(features[i]), "The render feature the filter is relative to",
                        features[i].Handle == side.Feature, ToggleDot.Radio, true))
                    {
                        side.Feature = features[i].Handle;
                        side.FeatureName = NameOf(features[i]);
                    }
                }
            }
            Header("Overlay");
            if (Cell("##debug_grid", 0, Icon.SceneGrid, "Grid", "Show the ground grid and the axis lines", options.Grid, ToggleDot.Check))
                options.Grid = !options.Grid;
            if (Cell("##debug_histogram", 1, Icon.Stats, "Histogram", "Show the exposed luminance of the view in stops around middle grey",
                options.Histogram, ToggleDot.Check))
                options.Histogram = !options.Histogram;
            if (Cell("##debug_density", 0, Icon.None, "Density Analysis", "Mark the textures with far more texels than they need at their distance",
                options.Density, ToggleDot.Check, true))
                options.Density = !options.Density;
            else if (options.Density)
            {
                if (Cell("##debug_density_target", 0, Icon.None, "Target", "Compare with the Texture Density Target of Project Settings > Rendering",
                    options.DensityReference == DensityReference.Target, ToggleDot.Radio))
                    options.DensityReference = DensityReference.Target;
                if (Cell("##debug_density_neighbours", 1, Icon.None, "Neighbours", "Compare with the other textures around the same distance",
                    options.DensityReference == DensityReference.Neighbours, ToggleDot.Radio))
                    options.DensityReference = DensityReference.Neighbours;
            }
            Header("A/B Split");
            if (Cell("##debug_split", 0, Icon.Split, "Split", "Show a second version of the view right of a split line you can drag",
                options.Split, ToggleDot.Check, true))
                options.Split = !options.Split;
        }

        private static string NameOf(RenderFeatureInstanceInfo feature) => feature.Name.Length > 0 ? feature.Name : feature.Key;

        // The histogram card: bars per bin, the middle grey and 0 / +-2.5 stop lines and the log average.
        public static unsafe void DrawHistogram(Painter draw, Rect area, in SceneViews.Histogram histogram, bool valid)
        {
            draw.RectFilled(area, new Color32(18, 19, 22, 210), 4.0f);
            Rect plot = new(new Vector2(area.min.x + 6.0f, area.min.y + 6.0f), new Vector2(area.max.x - 6.0f, area.max.y - 20.0f));
            if (!valid || histogram.Samples == 0)
            {
                draw.Text(new Vector2(plot.min.x, plot.min.y), Style.Color(StyleColor.TextDim), "Reading the luminance...");
                return;
            }
            uint peak = 1;
            for (int i = 0; i < SceneViews.HistogramBins; ++i)
                peak = Math.Max(peak, histogram.Bins[i]);
            float bin = plot.Width / SceneViews.HistogramBins;
            float range = histogram.MaxEV - histogram.MinEV;
            for (int i = 0; i < SceneViews.HistogramBins; ++i)
            {
                float height = plot.Height * MathF.Sqrt((float)histogram.Bins[i] / peak);
                float ev = histogram.MinEV + (i + 0.5f) * range / SceneViews.HistogramBins;
                Color32 color = ev < -5.0f ? new Color32(90, 70, 170, 255) : ev > 5.0f ? new Color32(220, 70, 50, 255) : new Color32(200, 204, 212, 255);
                draw.RectFilled(new Rect(new Vector2(plot.min.x + i * bin, plot.max.y - height), new Vector2(plot.min.x + (i + 1) * bin - 1.0f, plot.max.y)), color);
            }
            foreach (float mark in new[] { -5.0f, 0.0f, 5.0f })
            {
                float x = plot.min.x + (mark - histogram.MinEV) / range * plot.Width;
                draw.Line(new Vector2(x, plot.min.y), new Vector2(x, plot.max.y), mark == 0.0f ? Style.Color(StyleColor.Accent) : new Color32(255, 255, 255, 50), 1.0f);
            }
            float average = plot.min.x + (Math.Clamp(histogram.AverageEV, histogram.MinEV, histogram.MaxEV) - histogram.MinEV) / range * plot.Width;
            draw.Line(new Vector2(average, plot.min.y), new Vector2(average, plot.max.y), new Color32(240, 190, 60, 255), 1.5f);
            Color32 dim = Style.Color(StyleColor.TextDim);
            string low = histogram.MinEV.ToString("+0;-0", CultureInfo.InvariantCulture) + " EV";
            string high = histogram.MaxEV.ToString("+0;-0", CultureInfo.InvariantCulture) + " EV";
            string middle = "average " + histogram.AverageEV.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) + " EV";
            if (MathF.Abs(histogram.AdaptationEV) >= 0.05f)
                middle += "  adapted " + histogram.AdaptationEV.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) + " EV";
            float y = plot.max.y + 3.0f;
            draw.Text(new Vector2(plot.min.x, y), dim, low);
            draw.Text(new Vector2(plot.max.x - Gui.MeasureText(high).x, y), dim, high);
            draw.Text(new Vector2(MathF.Round((plot.min.x + plot.max.x - Gui.MeasureText(middle).x) * 0.5f), y), new Color32(240, 190, 60, 255), middle);
        }

        // A side's label chip.
        public static void DrawChip(Painter draw, Vector2 at, string text, bool alignRight)
        {
            Vector2 size = Gui.MeasureText(text);
            float x = alignRight ? at.x - size.x - 10.0f : at.x;
            draw.RectFilled(Rect.FromXYWH(x, at.y, size.x + 10.0f, size.y + 6.0f), new Color32(20, 22, 26, 200), 3.0f);
            draw.Text(new Vector2(x + 5.0f, at.y + 3.0f), Style.Color(StyleColor.Text), text);
        }
    }
}
