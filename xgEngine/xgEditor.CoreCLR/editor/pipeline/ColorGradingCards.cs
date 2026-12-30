// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;

namespace xgEditor.CoreCLR
{
    // The Info Cards of the Color Grading and Eye Adaptation settings and the Tonemap options.
    internal static class ColorGradingCards
    {
        private const string PictureFolder = "../editor/cards/";
        private const string ResetHint = "Right-click the row";

        private static readonly Dictionary<string, Texture?> _pictures = new();

        public static readonly InfoCard WhiteBalance = new("White Balance")
        {
            Subtitle = "Before the CDL, in linear color",
            Body = "Takes the color of the light out of the picture, or puts one in. White stays white at 6,500 K and Tint 0.",
        };

        public static readonly InfoCard Decision = new("ASC CDL")
        {
            Subtitle = "**A**merican **S**ociety of **C**inematographers **C**olor **D**ecision **L**ist",
            Body = "Ten numbers that other color tools read and write too:\n1. Red, green and blue each become (in x **Slope** + **Offset**) ^ **Power**.\n2. **Saturation** moves them from or to grey.",
            Facts =
            [
                new("Works in", "ACEScct: a step is about the same number of stops in shadows and highlights"),
                new("First", "Pick the **Tonemap** in the pipeline's Output Transform. It comes after the grade and changes how it looks"),
                new("Files", "`.cdl`, `.cc` and `.ccc`. They don't say their color space, so a CDL made in another one has the right numbers but looks different"),
            ],
        };

        private static readonly Dictionary<string, InfoCard> _settings = new(StringComparer.Ordinal)
        {
            ["Temperature"] = Card("Temperature", "The light the picture is taken to be lit by, in kelvin",
                "Higher is warmer, lower is cooler, like the white balance of a camera.",
                "temperature", "4,500 K, 6,500 K and 9,000 K", "6,500 K", "Sunsets, cold nights, matching two scenes"),
            ["Tint"] = Card("Tint", "From green to magenta",
                "Moves the white point across what Temperature moves. Lower is greener, higher is more magenta.",
                "tint", "-0.4, 0 and 0.4", "0", "Fluorescent or dreamy light, taking a color cast out"),
            ["Slope"] = Card("Slope", "Multiplies",
                "Changes highlights most and black least. **All** multiplies the three channels.",
                "slope", "All at 0.85, 1 and 1.15", "1", "Highlights and contrast: raise it and lower Offset"),
            ["Offset"] = Card("Offset", "Adds",
                "Moves everything by the same number of stops, like exposure: 0.057 is one stop. **All** is added to the three channels.",
                "offset", "All at -0.08, 0 and 0.08", "0", "The overall level, and a color in the shadows"),
            ["Power"] = Card("Power", "Bends the middle",
                "Above 1 is darker, below 1 is brighter, most in the middle tones. **All** multiplies the three channels.",
                "power", "All at 1.25, 1 and 0.8", "1", "Mid-tones, without moving black and white as much"),
            ["Saturation"] = Card("Saturation", "The amount of color",
                "0 is grey, above 1 is more colorful. Brightness stays about the same.",
                "saturation", "0.3, 1 and 1.5", "1", "Toy-like colors, or a washed-out memory"),
        };

        private static readonly InfoCard[] _tonemaps =
        [
            Tonemap("Neutral", "The default", "Keeps colors up to about 0.8 nearly as they are, then rolls highlights off toward white.",
                "neutral", "Bright, clean colors. A grade shows most directly", "No film look of its own"),
            Tonemap("ACES", "**A**cademy **C**olor **E**ncoding **S**ystem, a short fitted curve", "More contrast, with deep shadows, like film.",
                "aces", "Realistic, dramatic scenes", "Bright colors shift in hue"),
            Tonemap("Reinhard", "x / (1 + x)", "Squeezes all brightness into the picture: 1.0 becomes 0.5.",
                "reinhard", "Never cuts a highlight", "Soft, flat and darker"),
            Tonemap("None", "No curve", "Cuts everything above 1.0.",
                "none", "Unlit and flat art, exact colors", "Highlights burn out in patches"),
        ];

        private static readonly Dictionary<string, InfoCard> _adaptation = new(StringComparer.Ordinal)
        {
            ["Strength"] = Plain("Strength", "How much the eye evens out",
                "At 1 every scene ends up equally bright. Less keeps some of the difference, so night still looks darker than day.",
                "0.6", "0 turns the adaptation off, also in a mood"),
            ["NeutralBrightness"] = Plain("Neutral Brightness", "In stops around middle grey: 1 is twice as bright",
                "A scene this bright stays as it is. Raise it for a brighter picture, lower it for a darker one.",
                "0", "Use the mood's Exposure instead when only one place should be brighter"),
            ["MaxBrighten"] = Plain("Max Brighten", "In stops",
                "How far dark places are lifted at most.",
                "3 (8 times)", "About 1 in a cave's mood keeps it gloomy"),
            ["MaxDarken"] = Plain("Max Darken", "In stops",
                "How far bright places are lowered at most.",
                "3 (an eighth)", "Less lets snow and sunlight stay dazzling"),
            ["TimeToDark"] = Plain("Time to Dark", "In seconds",
                "How long it takes to see in the dark after stepping in: 90% of the way in this time.",
                "2 s", "Real eyes need minutes; games feel right at 1 to 4 s. 0 is at once"),
            ["TimeToBright"] = Plain("Time to Bright", "In seconds",
                "How long bright light dazzles after stepping out: 90% of the way in this time.",
                "0.5 s", "Shorter than Time to Dark, like real eyes. 0 is at once"),
            ["IgnoreDarkest"] = Plain("Ignore Darkest", "Percent of the picture",
                "Leaves out the darkest part when the brightness is measured, so a black corner doesn't brighten the rest.",
                "10%", "Black pixels never count"),
            ["IgnoreBrightest"] = Plain("Ignore Brightest", "Percent of the picture",
                "Leaves out the brightest part, so a lamp or a patch of sky doesn't darken the rest.",
                "10%", "Raise it when lamps still pull the picture down"),
        };

        // In the order of xg.TonemapCurve.
        public static InfoCard? ForTonemap(int option) => option >= 0 && option < _tonemaps.Length ? _tonemaps[option] : null;

        public static InfoCard? For(string type, string setting) => type switch
        {
            ColorGradingFields.TypeId => _settings.GetValueOrDefault(setting),
            PipelineAsset.EyeAdaptationType => _adaptation.GetValueOrDefault(setting),
            _ => null,
        };

        private static InfoCard Plain(string title, string subtitle, string body, string standard, string tip) => new(title)
        {
            Subtitle = subtitle,
            Body = body,
            Facts = [new("Default", standard), new("Tip", tip), new("Reset", ResetHint)],
        };

        private static InfoCard Card(string title, string subtitle, string body, string picture, string caption, string neutral, string good) => new(title)
        {
            Subtitle = subtitle,
            Body = body,
            Picture = () => Picture("color-grading-" + picture),
            PictureCaption = caption,
            Facts = [new("No change", neutral), new("Good for", good), new("Reset", ResetHint)],
        };

        private static InfoCard Tonemap(string title, string subtitle, string body, string picture, string good, string weak) => new(title)
        {
            Subtitle = subtitle,
            Body = body,
            Picture = () => Picture("tonemap-" + picture),
            PictureCaption = "A bright scene with this mode",
            Facts = [new("Good for", good), new("Weak at", weak)],
        };

        private static Texture? Picture(string name)
        {
            if (_pictures.TryGetValue(name, out Texture? texture))
                return texture;
            string path = $"{PictureFolder}{name}.png";
            if (ImageFile.LoadRGBA(path, out int width, out int height) is byte[] pixels)
                texture = new Texture(pixels, width, height);
            else
                Debug.LogWarning($"[Editor] Could not load {path}");
            return _pictures[name] = texture;
        }
    }
}
