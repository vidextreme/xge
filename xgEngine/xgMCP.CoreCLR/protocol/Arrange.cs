// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

namespace xg.mcp
{
    // Where the arranging operations of scene_edit put things. Positions along one axis unless they say otherwise.
    public static class Arrange
    {
        private const int ScatterTries = 200;

        // How far each span moves so that its edge (0 = min, 0.5 = center, 1 = max) is at the target.
        public static double[] Align(IReadOnlyList<(double Min, double Max)> spans, double edge, double target) =>
            spans.Select(s => target - (s.Min + (s.Max - s.Min) * edge)).ToArray();

        // With a gap: each span starts that far after the one before it, in the given order, and the first stays. Without:
        // equal gaps between the two outermost, which stay (negative when there isn't enough room).
        public static double[] Distribute(IReadOnlyList<(double Min, double Max)> spans, double? gap)
        {
            double[] offsets = new double[spans.Count];
            int[] order = Enumerable.Range(0, spans.Count).ToArray();
            if (spans.Count < 2)
                return offsets;
            double space;
            if (gap is { } given)
            {
                space = given;
            }
            else
            {
                order = order.OrderBy(i => spans[i].Min + spans[i].Max).ToArray();
                space = (spans[order[^1]].Max - spans[order[0]].Min - spans.Sum(s => s.Max - s.Min)) / (spans.Count - 1);
            }
            double end = spans[order[0]].Max;
            for (int i = 1; i < order.Length; i++)
            {
                if (gap is null && i == order.Length - 1)
                    break;
                (double min, double max) = spans[order[i]];
                offsets[order[i]] = end + space - min;
                end += space + (max - min);
            }
            return offsets;
        }

        // Cells from the origin: columns along X, then the next row along Z.
        public static (double X, double Z)[] Grid(int count, int columns, double spacingX, double spacingZ) =>
            Enumerable.Range(0, count).Select(i => (i % columns * spacingX, i / columns * spacingZ)).ToArray();

        // Random points in a box, at least spacing apart on the ground (X and Z); null when they don't fit. The turn is in
        // degrees. The same seed gives the same points.
        public static (double X, double Y, double Z, double Turn)[]? Scatter(int count, double[] min, double[] max, double spacing, int seed)
        {
            Random random = new(seed);
            List<(double X, double Y, double Z, double Turn)> points = new();
            for (int i = 0; i < count; i++)
            {
                bool placed = false;
                for (int attempt = 0; attempt < ScatterTries && !placed; attempt++)
                {
                    double x = min[0] + random.NextDouble() * (max[0] - min[0]);
                    double y = min[1] + random.NextDouble() * (max[1] - min[1]);
                    double z = min[2] + random.NextDouble() * (max[2] - min[2]);
                    double turn = random.NextDouble() * 360.0;
                    placed = points.All(p => (p.X - x) * (p.X - x) + (p.Z - z) * (p.Z - z) >= spacing * spacing);
                    if (placed)
                        points.Add((x, y, z, turn));
                }
                if (!placed)
                    return null;
            }
            return points.ToArray();
        }
    }
}
