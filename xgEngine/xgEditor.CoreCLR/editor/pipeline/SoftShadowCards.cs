// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The Soft Shadows setting's options, in the order of xg.SoftShadows, and their Info Cards with a picture of each.
    internal static class SoftShadowCards
    {
        private const string PictureFolder = "../editor/cards/";
        private const string PCF = "**P**ercentage-**C**loser **F**iltering";
        private const string PCSS = "**P**ercentage-**C**loser **S**oft **S**hadows";
        private const string OPCF = "**O**ccasional " + PCF;
        private const string Post = "https://my-pseudocode-life.blogspot.com/2009/06/light-prepass-cascaded-shadow-mapping_30.html";

        public static readonly string[] Names =
        [
            "By Quality Tier",
            "Off (Weighted 3x3)",
            "Low (PCSS 8+8)",
            "Medium (PCSS 16+16)",
            "Medium (O-PCF 8+8)",
            "High (O-PCF 16+16)",
        ];

        private static readonly SoftShadows[] _byTier = [SoftShadows.Off, SoftShadows.OPCF8, SoftShadows.OPCF16];
        private static readonly InfoCard[] _tierCards = [TierCard(0), TierCard(1), TierCard(2)];
        private static readonly Dictionary<string, Texture?> _pictures = new();

        private static readonly InfoCard[] _cards =
        [
            Card(SoftShadows.Off, "Based on PCF: " + PCF,
                "Compares 3 x 3 shadow map texels and blends them by where the pixel lies between them. Every edge is equally sharp.",
                "off", "0.02 ms", "Slow graphics cards", "No soft shadows"),
            Card(SoftShadows.PCSS8, PCSS, SearchSteps(8), "pcss8", "0.07 ms", "The cheapest soft shadows", "Holes in thin shadows, bands in wide ones"),
            Card(SoftShadows.PCSS16, PCSS, SearchSteps(16), "pcss16", "0.12 ms", "A sun that always moves", "A few specks in thin shadows"),
            Card(SoftShadows.OPCF8, OPCF, GateSteps(8), "opcf8", "0.11 ms, 0.17 ms while the sun moves", "A sun that stands still; keeps thin shadows", "Some bands in wide shadows"),
            Card(SoftShadows.OPCF16, OPCF, GateSteps(16), "opcf16", "0.15 ms, 0.21 ms while the sun moves", "The best picture", "Costs the most"),
        ];

        public static InfoCard? For(int option, RenderQualityTier tier) =>
            option == 0 ? _tierCards[Math.Clamp((int)tier, 0, 2)] : option > 0 && option <= _cards.Length ? _cards[option - 1] : null;

        private static string SearchSteps(int taps) =>
            $"1. {taps} taps look for what blocks the light.\n2. The farther away it is, the wider the blur.\n3. {taps} more taps smooth the edge.";

        private static string GateSteps(int taps) =>
            "1. A small map of nearest and farthest depths tells if an edge is near.\n2. Fully lit or fully dark: stop there. That is the \"occasional\" part.\n"
            + $"3. Otherwise {taps} taps find the blocker and {taps} smooth the edge.";

        private static InfoCard TierCard(int tier) => new(Names[0])
        {
            Subtitle = "Now " + Names[(int)_byTier[tier]],
            Body = "Follows the Quality Tier above.",
            Facts = [new("Low", Names[(int)_byTier[0]]), new("Medium", Names[(int)_byTier[1]]), new("High", Names[(int)_byTier[2]])],
        };

        private static InfoCard Card(SoftShadows way, string acronym, string body, string picture, string cost, string good, string weak)
        {
            List<InfoCardFact> facts =
            [
                new("GPU time", cost + "\n2° sun, 1920 x 1080, RTX 3070 Ti"),
                new("Good for", good),
                new("Weak at", weak),
            ];
            if (way != SoftShadows.Off)
                facts.Add(new("Tap", "One read of the shadow map"));
            if (way >= SoftShadows.OPCF8)
                facts.Add(new("Source", "my-pseudocode-life.blogspot.com", Post));
            return new InfoCard(Names[(int)way])
            {
                Subtitle = acronym,
                Body = body,
                Picture = () => Picture(picture),
                PictureCaption = "A ladder and a ball in a 3° sun",
                Zoom = 2.72f,
                ZoomStart = new Vector2(0.755f, 0.814f),
                Facts = facts,
            };
        }

        private static Texture? Picture(string name)
        {
            if (_pictures.TryGetValue(name, out Texture? texture))
                return texture;
            string path = $"{PictureFolder}soft-shadows-{name}.png";
            if (ImageFile.LoadRGBA(path, out int width, out int height) is byte[] pixels)
                texture = new Texture(pixels, width, height);
            else
                Debug.LogWarning($"[Editor] Could not load {path}");
            return _pictures[name] = texture;
        }
    }
}
