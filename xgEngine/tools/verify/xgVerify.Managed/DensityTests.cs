// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.editor;

internal static partial class Program
{
    private static void TestDensityAnalysis()
    {
        uint slot = 0;
        DensitySample Sample(ulong owner, ulong texture, int size, float density, float distance, int samples = 100) => new()
        {
            Owner = owner, Slot = slot++, Texture = texture, Width = size, Height = size, Samples = samples, TexelsPerMetre = density, Distance = distance,
            Left = 0.1f * owner, Top = 0.2f, Right = 0.1f * owner + 0.05f, Bottom = 0.3f,
        };
        bool Near(float a, float b) => MathF.Abs(a - b) <= MathF.Abs(b) * 1e-3f;

        DensitySample[] samples =
        {
            Sample(1, 10, 2048, 3994.0f, 9.0f), Sample(2, 10, 2048, 2100.0f, 20.0f), Sample(3, 11, 1024, 1330.0f, 6.0f), Sample(4, 12, 512, 512.0f, 12.0f),
            Sample(5, 13, 1024, 1023.0f, 12.0f), Sample(6, 0, 0, 9000.0f, 5.0f), Sample(7, 14, 8, 9000.0f, 5.0f), Sample(8, 15, 1024, 9000.0f, 5.0f, 5),
        };
        DensityAnalysis target = DensityAnalysis.Of(samples, DensityReference.Target, 512.0f, 0.001f, false);
        Check(target.Objects.Count == 5 && target.Unknown == 0, "untextured, plain colour and tiny objects are left out");
        Check(target.Textures.Count == 2 && target.Textures[0].Texture == 10 && target.Textures[0].Number == 1 && target.Textures[1].Texture == 11 && target.Textures[1].Number == 2, "too dense above twice the target, the densest first");
        Check(Near(target.Textures[0].Worst.Factor, 7.8f) && target.Textures[0].Worst.Measured.Owner == 1 && target.Textures[0].Objects.Count == 2, "objects with the same texture share its number");
        Check(target.Textures[0].FitWidth == 512 && target.Textures[1].FitWidth == 512 && target.Textures[1].FitHeight == 512, "the size that fits halves until it is within twice the target");
        Check(Near(target.TexelsPerPixel(3994.0f, 9.0f), 35.946f), "texels per pixel grow with the distance");

        Check(DensityAnalysis.Of([Sample(1, 10, 512, 1024.0f, 9.0f)], DensityReference.Target, 512.0f, 0.001f, false).Textures.Count == 0, "exactly twice the target is fine");
        samples[1] = Sample(2, 10, 2048, 600.0f, 20.0f);
        DensityTexture shared = DensityAnalysis.Of(samples, DensityReference.Target, 512.0f, 0.001f, false).Textures[0];
        Check(shared.Objects.Count == 1 && shared.FitWidth == 2048 && !shared.Fits, "a texture another object needs keeps its size");

        DensitySample[] parts = { Sample(1, 10, 512, 100.0f, 4.0f, 30), Sample(1, 10, 512, 400.0f, 8.0f, 30), Sample(1, 11, 512, 100.0f, 4.0f, 30) };
        parts[1].Right = 0.9f;
        DensityAnalysis merged = DensityAnalysis.Of(parts, DensityReference.Target, 512.0f, 0.001f, false);
        Check(merged.Objects.Count == 2 && Near(merged.Objects[0].Measured.TexelsPerMetre, 200.0f) && Near(merged.Objects[0].Measured.Distance, 6.0f)
            && merged.Objects[0].Measured.Right == 0.9f && merged.Objects[0].Measured.Samples == 60, "an actor's parts with one texture are one object");
        parts[0].Owner = parts[1].Owner = 0;
        Check(DensityAnalysis.Of(parts, DensityReference.Target, 512.0f, 0.001f, false).Objects.Count == 3, "draws without an actor stay apart");

        DensitySample[] around =
        {
            Sample(1, 1, 512, 100.0f, 10.0f), Sample(2, 2, 512, 110.0f, 11.0f), Sample(3, 3, 512, 90.0f, 9.0f), Sample(4, 4, 512, 120.0f, 12.0f),
            Sample(5, 5, 2048, 480.0f, 10.0f), Sample(6, 5, 2048, 480.0f, 10.5f), Sample(7, 6, 512, 480.0f, 60.0f),
        };
        DensityAnalysis near = DensityAnalysis.Of(around, DensityReference.Neighbours, 512.0f, 0.001f, false);
        Check(near.Textures.Count == 1 && near.Textures[0].Texture == 5 && near.Textures[0].Objects.Count == 2 && Near(near.Textures[0].Worst.Reference, MathF.Sqrt(100.0f * 110.0f)), "neighbours are the other textures around the same distance");
        Check(near.Unknown == 1 && near.Objects[^1].Factor == 0.0f && near.Textures[0].FitWidth == 512, "an object without neighbours isn't judged");
        Check(DensityAnalysis.Of(around, DensityReference.Target, 512.0f, 0.001f, false).Textures.Count == 0, "the same view is fine against its target");
        Check(DensityAnalysis.Of(around, DensityReference.Neighbours, 512.0f, 0.001f, true) is { Unknown: 0, Textures.Count: 2 } flat && flat.TexelsPerPixel(500.0f, 80.0f) == 0.5f, "an orthographic view has no distance");
        Check(DensityAnalysis.Of(around.AsSpan(0, 3), DensityReference.Neighbours, 512.0f, 0.001f, false) is { Unknown: 3, Textures.Count: 0 }, "too few neighbours flag nothing");
        Check(DensityAnalysis.Of(default, DensityReference.Target, 512.0f, 0.001f, false) is { Objects.Count: 0, Textures.Count: 0 }, "an empty view");
    }
}
