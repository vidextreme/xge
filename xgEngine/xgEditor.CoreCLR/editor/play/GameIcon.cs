// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The image a game's icon is made from: finding and reading it, and how it looks in small sizes.
    internal static class GameIcon
    {
        public const string Kind = "image";
        public const string PickTip = "The picture of the game's file, window and taskbar button. A square image of 256 pixels or more";
        private const float PreviewGap = 12.0f;

        private sealed record Known(DateTime Time, int Width, int Height, Texture?[] Previews);

        private static readonly int[] _previewSizes = { 48, 32, 16 };
        private static readonly Dictionary<string, Known> _known = new(StringComparer.OrdinalIgnoreCase);

        public static AssetPicker NewPicker() => new() { Filter = c => Path.GetExtension(c.Path).ToLowerInvariant() is ".png" or ".bmp" or ".tga" };

        // The image's file, or null when the asset is gone.
        public static string? PathOf(string guid) =>
            guid.Length > 0 && ProjectService.Assets is { } assets && assets.PathOf(guid) is { } path && File.Exists(assets.FullPath(path)) ? assets.FullPath(path) : null;

        // What to know about the icon, or null when it is fine.
        public static string? Problem(string guid)
        {
            if (guid.Length == 0)
                return "No icon: the game's file has the system's default one";
            if (PathOf(guid) is not { } path)
                return "The icon's image is missing";
            string name = Path.GetFileNameWithoutExtension(path);
            if (Read(path) is not { Width: > 0 } image)
                return $"The icon {name} can't be read";
            if (image.Width != image.Height)
                return $"The icon {name} isn't square ({image.Width} x {image.Height}). It gets empty borders";
            return image.Width < GameIconImage.Largest ? $"The icon {name} is only {image.Width} pixels wide, so large icons are blurry. Use {GameIconImage.Largest} or more" : null;
        }

        // The icon as the game will have it, at 48, 32 or 16 pixels. Null without an image.
        public static Texture? Preview(string guid, int size) =>
            PathOf(guid) is { } path ? Read(path).Previews[Array.IndexOf(_previewSizes, size)] : null;

        // The sizes next to each other, starting at left. Draws nothing without an image.
        public static void DrawPreviews(string id, string guid, float left)
        {
            if (Preview(guid, _previewSizes[0]) is null)
                return;
            float line = Gui.MeasureText("0").y;
            using var canvas = Gui.Canvas(id, new Vector2(MathF.Max(Gui.AvailableSize.x, 160.0f), _previewSizes[0] + line + 6.0f));
            float x = left;
            foreach (int size in _previewSizes)
            {
                if (Preview(guid, size) is { } texture)
                    canvas.Draw.Image(texture, Rect.FromXYWH(MathF.Round(x), 2.0f + _previewSizes[0] - size, size, size));
                string text = size.ToString();
                canvas.Draw.Text(new Vector2(MathF.Round(x + (size - Gui.MeasureText(text).x) * 0.5f), _previewSizes[0] + 4.0f), Style.Color(StyleColor.TextDim), text);
                x += size + PreviewGap;
            }
        }

        private static Known Read(string path)
        {
            DateTime time = File.GetLastWriteTimeUtc(path);
            if (_known.TryGetValue(path, out Known? known) && known.Time == time)
                return known;
            foreach (Texture? old in known?.Previews ?? Array.Empty<Texture?>())
                old?.Dispose();
            byte[]? pixels = ImageFile.LoadRGBA(path, out int width, out int height);
            Texture?[] previews = new Texture?[_previewSizes.Length];
            if (pixels is not null)
                for (int i = 0; i < previews.Length; i++)
                    previews[i] = new Texture(GameIconImage.Square(pixels, width, height, _previewSizes[i]), _previewSizes[i], _previewSizes[i]);
            return _known[path] = new Known(time, pixels is null ? 0 : width, pixels is null ? 0 : height, previews);
        }
    }
}
