// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

namespace xg.editor
{
    // What a texture's density is compared with: the project's texels per metre, or the surfaces around the same distance.
    public enum DensityReference
    {
        Target = 0,
        Neighbours = 1,
    }

    // One measured draw of a view. Left, Top, Right and Bottom are its part of the view, 0..1.
    public struct DensitySample
    {
        // The actor it belongs to (0: none).
        public ulong Owner;
        public uint Slot;
        public ulong Texture;
        public int Width;
        public int Height;
        public int Samples;
        public float TexelsPerMetre;
        public float Distance;
        public float Left;
        public float Top;
        public float Right;
        public float Bottom;
    }

    // The draws of one actor with the same texture.
    public sealed class DensityObject
    {
        public DensitySample Measured;
        // The texels per metre it is compared with; 0 when there is nothing to compare it with.
        public float Reference;
        public float Factor => Reference > 0.0f ? Measured.TexelsPerMetre / Reference : 0.0f;
        public bool Dense => Factor >= DensityAnalysis.DenseFrom;
    }

    // A texture that is too dense on at least one object.
    public sealed class DensityTexture
    {
        // From 1, the densest first.
        public int Number;
        public ulong Texture;
        public int Width;
        public int Height;
        // The size that still leaves every object in view with at least the density it is compared with. The current size when an
        // object needs all of it.
        public int FitWidth;
        public int FitHeight;
        // The objects it is too dense on, the densest first.
        public readonly List<DensityObject> Objects = new();
        public DensityObject Worst => Objects[0];
        public bool Fits => FitWidth < Width || FitHeight < Height;
    }

    // Finds the textures of a view with far more texels than their distance needs, from the renderer's measured draws.
    public sealed class DensityAnalysis
    {
        // Times the reference above which a texture is too dense (a little over two, so that one with exactly twice as many texels
        // is fine), and from which it is far too dense.
        public const float DenseFrom = 2.02f;
        public const float HighFrom = 4.0f;
        // Textures up to this size are plain colours.
        public const int SmallestTexture = 8;
        // Objects with fewer measured pixels than this are left out.
        public const int SmallestObject = 6;
        // Neighbours are at most this many times nearer or farther, and there have to be this many with other textures.
        public const float NeighbourRange = 1.5f;
        public const int FewestNeighbours = 4;

        public DensityReference Reference { get; private init; }
        public float Target { get; private init; }
        // Metres a pixel covers: at any distance of an orthographic view, else at one metre.
        public float MetresPerPixel { get; private init; }
        public bool Orthographic { get; private init; }
        public List<DensityObject> Objects { get; } = new();
        public List<DensityTexture> Textures { get; } = new();
        // Objects without enough neighbours to compare them with.
        public int Unknown { get; private set; }

        public static DensityAnalysis Of(ReadOnlySpan<DensitySample> samples, DensityReference reference, float target, float metresPerPixel, bool orthographic)
        {
            DensityAnalysis analysis = new() { Reference = reference, Target = target, MetresPerPixel = metresPerPixel, Orthographic = orthographic };
            Dictionary<(ulong Owner, uint Slot, ulong Texture), DensityObject> objects = new();
            foreach (ref readonly DensitySample sample in samples)
            {
                if (sample.Texture == 0 || Math.Max(sample.Width, sample.Height) <= SmallestTexture || sample.Samples <= 0 || !(sample.TexelsPerMetre > 0.0f))
                    continue;
                var key = (sample.Owner, sample.Owner == 0 ? sample.Slot : 0u, sample.Texture);
                if (objects.TryGetValue(key, out DensityObject? known))
                    Merge(ref known.Measured, sample);
                else
                    objects.Add(key, new DensityObject { Measured = sample });
            }
            analysis.Objects.AddRange(objects.Values.Where(o => o.Measured.Samples >= SmallestObject));
            foreach (DensityObject item in analysis.Objects)
            {
                item.Reference = reference == DensityReference.Target ? target : analysis.Usual(item.Measured.Distance, item.Measured.Texture);
                if (item.Reference <= 0.0f)
                    ++analysis.Unknown;
            }
            foreach (IGrouping<ulong, DensityObject> uses in analysis.Objects.GroupBy(o => o.Measured.Texture))
            {
                if (!uses.Any(o => o.Dense))
                    continue;
                DensitySample first = uses.First().Measured;
                DensityTexture texture = new() { Texture = uses.Key, Width = first.Width, Height = first.Height, FitWidth = first.Width, FitHeight = first.Height };
                texture.Objects.AddRange(uses.Where(o => o.Dense).OrderByDescending(o => o.Factor));
                for (float least = uses.Where(o => o.Reference > 0.0f).Min(o => o.Factor); least >= DenseFrom && Math.Max(texture.FitWidth, texture.FitHeight) > SmallestTexture; least *= 0.5f)
                {
                    texture.FitWidth = Math.Max(texture.FitWidth / 2, 1);
                    texture.FitHeight = Math.Max(texture.FitHeight / 2, 1);
                }
                analysis.Textures.Add(texture);
            }
            analysis.Textures.Sort((a, b) => b.Worst.Factor.CompareTo(a.Worst.Factor));
            for (int i = 0; i < analysis.Textures.Count; ++i)
                analysis.Textures[i].Number = i + 1;
            return analysis;
        }

        // The texels of a density that land on one pixel at a distance.
        public float TexelsPerPixel(float texelsPerMetre, float distance) => texelsPerMetre * MetresPerPixel * (Orthographic ? 1.0f : distance);

        // The median texels per metre of the objects around a distance (every object of an orthographic view), without those of a
        // texture; 0 with too few of them.
        public float Usual(float distance, ulong without = 0)
        {
            List<float> near = new();
            foreach (DensityObject item in Objects)
                if (item.Measured.Texture != without && (Orthographic || (item.Measured.Distance <= distance * NeighbourRange && item.Measured.Distance * NeighbourRange >= distance)))
                    near.Add(item.Measured.TexelsPerMetre);
            if (near.Count < FewestNeighbours)
                return 0.0f;
            near.Sort();
            return near.Count % 2 == 1 ? near[near.Count / 2] : MathF.Sqrt(near[near.Count / 2 - 1] * near[near.Count / 2]);
        }

        private static void Merge(ref DensitySample into, in DensitySample from)
        {
            float share = (float)from.Samples / (into.Samples + from.Samples);
            into.TexelsPerMetre = MathF.Exp(MathF.Log(into.TexelsPerMetre) * (1.0f - share) + MathF.Log(from.TexelsPerMetre) * share);
            into.Distance += (from.Distance - into.Distance) * share;
            into.Samples += from.Samples;
            into.Left = MathF.Min(into.Left, from.Left);
            into.Top = MathF.Min(into.Top, from.Top);
            into.Right = MathF.Max(into.Right, from.Right);
            into.Bottom = MathF.Max(into.Bottom, from.Bottom);
        }
    }
}
