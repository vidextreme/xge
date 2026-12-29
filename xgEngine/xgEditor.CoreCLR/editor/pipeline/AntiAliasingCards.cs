// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The Anti-Aliasing setting's options, in the order of xg.AntiAliasing, and their Info Cards with a picture of each.
    internal static class AntiAliasingCards
    {
        private const string PictureFolder = "../editor/cards/";

        public static readonly string[] Names =
        [
            "By Quality Tier",
            "Off",
            "Low (FXAA)",
            "Medium (SMAA)",
            "High (TAA)",
        ];

        private static readonly AntiAliasing[] _byTier = [AntiAliasing.FXAA, AntiAliasing.SMAA, AntiAliasing.TAA];
        private static readonly InfoCard[] _tierCards = [TierCard(0), TierCard(1), TierCard(2)];
        private static readonly Dictionary<string, Texture?> _pictures = new();

        private static readonly InfoCard[] _cards =
        [
            Card(AntiAliasing.Off, "No smoothing", "Every pixel shows what lies at its middle, so slanted edges look like stairs.",
                "off", "None", "Slow graphics cards", "Jagged edges that crawl when the camera moves"),
            Card(AntiAliasing.FXAA, "**F**ast Appro**x**imate **A**nti-**A**liasing",
                "1. Find the edges in the finished picture.\n2. Follow each one to its ends.\n3. Blend the pixels along it.",
                "fxaa", "0.08 ms", "The cheapest smooth edges", "Softens fine textures a little; thin things flicker"),
            Card(AntiAliasing.SMAA, "**S**ubpixel **M**orphological **A**nti-**A**liasing",
                "1. Find the edges in the finished picture.\n2. Look up the shape each edge has.\n3. Blend the pixels by how much of them it covers.",
                "smaa", "0.2 ms", "Clean edges and sharp corners", "Things thinner than a pixel still flicker"),
            Card(AntiAliasing.TAA, "**T**emporal **A**nti-**A**liasing",
                "1. Draw every frame shifted by a part of a pixel.\n2. Follow what moved since the last frame.\n3. Mix the frame into the ones before it.",
                "taa", "0.2 ms", "Thin things, fine patterns and slow cameras", "Softer in motion; thin things can flicker when the camera is fast. Only the game's own view: the Scene view, previews and render textures get SMAA"),
        ];

        public static InfoCard? For(int option, RenderQualityTier tier) =>
            option == 0 ? _tierCards[Math.Clamp((int)tier, 0, 2)] : option > 0 && option <= _cards.Length ? _cards[option - 1] : null;

        private static InfoCard TierCard(int tier) => new(Names[0])
        {
            Subtitle = "Now " + Names[(int)_byTier[tier]],
            Body = "Follows the Quality Tier above. Off without a graphics card.",
            Facts = [new("Low", Names[(int)_byTier[0]]), new("Medium", Names[(int)_byTier[1]]), new("High", Names[(int)_byTier[2]])],
        };

        private static InfoCard Card(AntiAliasing way, string acronym, string body, string picture, string cost, string good, string weak) => new(Names[(int)way])
        {
            Subtitle = acronym,
            Body = body,
            Picture = () => Picture(picture),
            PictureCaption = "Posts, a fence and a ball",
            Zoom = 4.0f,
            ZoomStart = new Vector2(0.45f, 0.59f),
            Facts =
            [
                new("GPU time", way == AntiAliasing.Off ? cost : cost + "\n1920 x 1080, RTX 3070 Ti"),
                new("Good for", good),
                new("Weak at", weak),
            ],
        };

        private static Texture? Picture(string name)
        {
            if (_pictures.TryGetValue(name, out Texture? texture))
                return texture;
            string path = $"{PictureFolder}anti-aliasing-{name}.png";
            if (ImageFile.LoadRGBA(path, out int width, out int height) is byte[] pixels)
                texture = new Texture(pixels, width, height);
            else
                Debug.LogWarning($"[Editor] Could not load {path}");
            return _pictures[name] = texture;
        }
    }
}
