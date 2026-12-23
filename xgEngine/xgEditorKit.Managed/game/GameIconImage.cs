// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Buffers.Binary;

namespace xg.editor
{
    // A game icon's pictures, made from tightly packed RGBA8 pixels of any size.
    public static class GameIconImage
    {
        // What Windows picks from: lists, the title bar, the taskbar and large icons, at usual display scales.
        private static readonly int[] _sizes = { 16, 24, 32, 48, 64, 128, 256 };

        public const int Largest = 256;

        // The sizes worth making from an image: none larger than the image, but always the smallest.
        public static IReadOnlyList<int> SizesFor(int width, int height) => _sizes.Where(s => s == _sizes[0] || s <= Math.Max(width, height)).ToList();

        // A square picture with the whole image in its middle. What the image doesn't cover is transparent.
        public static byte[] Square(byte[] rgba, int width, int height, int size)
        {
            if (width <= 0 || height <= 0 || size <= 0 || rgba.Length < width * height * 4)
                throw new ArgumentException("The image has no pixels");
            int side = Math.Max(width, height), high = side;
            byte[] square = rgba;
            if (width != height)
            {
                square = new byte[side * side * 4];
                int left = (side - width) / 2, top = (side - height) / 2;
                for (int y = 0; y < height; y++)
                    rgba.AsSpan(y * width * 4, width * 4).CopyTo(square.AsSpan(((top + y) * side + left) * 4));
            }
            return side == size ? square : IconImage.Shrink(square, ref side, ref high, size);
        }

        // An RT_ICON resource: a 32-bit bitmap from bottom to top, then an empty mask (the opacity is in the colours).
        public static byte[] ToResource(ReadOnlySpan<byte> square, int size)
        {
            int mask = (size + 31) / 32 * 4 * size;
            byte[] data = new byte[40 + size * size * 4 + mask];
            BinaryPrimitives.WriteInt32LittleEndian(data, 40);
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), size);
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), size * 2);
            BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(12), 1);
            BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(14), 32);
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(20), size * size * 4 + mask);
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    int from = (y * size + x) * 4, to = 40 + ((size - 1 - y) * size + x) * 4;
                    data[to] = square[from + 2];
                    data[to + 1] = square[from + 1];
                    data[to + 2] = square[from];
                    data[to + 3] = square[from + 3];
                }
            return data;
        }

        // An RT_GROUP_ICON resource: the sizes there are. The icon of sizes[i] has the resource id i + 1.
        public static byte[] ToGroup(IReadOnlyList<int> sizes, IReadOnlyList<int> lengths)
        {
            byte[] data = new byte[6 + sizes.Count * 14];
            BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(2), 1);
            BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(4), (short)sizes.Count);
            for (int i = 0; i < sizes.Count; i++)
            {
                Span<byte> entry = data.AsSpan(6 + i * 14, 14);
                entry[0] = entry[1] = (byte)(sizes[i] % 256);
                BinaryPrimitives.WriteInt16LittleEndian(entry[4..], 1);
                BinaryPrimitives.WriteInt16LittleEndian(entry[6..], 32);
                BinaryPrimitives.WriteInt32LittleEndian(entry[8..], lengths[i]);
                BinaryPrimitives.WriteInt16LittleEndian(entry[12..], (short)(i + 1));
            }
            return data;
        }
    }
}
