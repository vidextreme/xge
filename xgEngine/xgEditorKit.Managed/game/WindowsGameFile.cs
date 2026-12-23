// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace xg.editor
{
    // Changes to the copy of xge.exe that a Windows game starts with: whether it opens a console, its icon, and what its
    // file properties say.
    public static partial class WindowsGameFile
    {
        private const ushort WindowProgram = 2;
        private const ushort ConsoleProgram = 3;
        private const ushort IconResource = 3;
        private const ushort IconGroupResource = 14;
        private const ushort VersionResource = 16;
        private const int ItemUpdated = 0x2000;
        private const uint PathText = 0x0005;
        private const ushort AnyLanguage = 0;
        private const int SubsystemOffset = 24 + 68;

        // Throws InvalidDataException for a file that isn't a Windows program.
        public static void SetConsole(string path, bool console)
        {
            using FileStream file = new(path, FileMode.Open, FileAccess.ReadWrite);
            long at = SubsystemPosition(file);
            Span<byte> value = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16LittleEndian(value, console ? ConsoleProgram : WindowProgram);
            file.Position = at;
            file.Write(value);
        }

        public static bool HasConsole(string path)
        {
            using FileStream file = new(path, FileMode.Open, FileAccess.Read);
            file.Position = SubsystemPosition(file);
            Span<byte> value = stackalloc byte[2];
            file.ReadExactly(value);
            return BinaryPrimitives.ReadUInt16LittleEndian(value) == ConsoleProgram;
        }

        private static long SubsystemPosition(FileStream file)
        {
            Span<byte> value = stackalloc byte[4];
            if (file.Length > 0x40)
            {
                file.Position = 0x3C;
                file.ReadExactly(value);
                long header = BinaryPrimitives.ReadUInt32LittleEndian(value);
                if (header + SubsystemOffset + 2 <= file.Length)
                {
                    file.Position = header;
                    file.ReadExactly(value);
                    if (value.SequenceEqual("PE\0\0"u8))
                        return header + SubsystemOffset;
                }
            }
            throw new InvalidDataException($"{Path.GetFileName(file.Name)} isn't a Windows program");
        }

        // Writes the name and version that Explorer shows. Throws IOException when Windows refuses.
        [SupportedOSPlatform("windows")]
        public static void SetVersion(string path, string title, string version, int buildNumber) =>
            SetResources(path, "version", (VersionResource, 1, VersionInfo(title, version, buildNumber, Path.GetFileName(path))));

        // Writes the icon, in every size worth making, from RGBA8 pixels. Explorer and the game's windows show it. Throws
        // IOException when Windows refuses.
        [SupportedOSPlatform("windows")]
        public static void SetIcon(string path, byte[] rgba, int width, int height)
        {
            IReadOnlyList<int> sizes = GameIconImage.SizesFor(width, height);
            List<(ushort, ushort, byte[] Data)> resources = new();
            foreach (int size in sizes)
                resources.Add((IconResource, (ushort)(resources.Count + 1), GameIconImage.ToResource(GameIconImage.Square(rgba, width, height, size), size)));
            resources.Add((IconGroupResource, 1, GameIconImage.ToGroup(sizes, resources.Select(r => r.Data.Length).ToList())));
            SetResources(path, "icon", resources.ToArray());
        }

        // Makes Explorer look at a file again: it remembers icons by path.
        [SupportedOSPlatform("windows")]
        public static void ShowChanged(string path) => SHChangeNotify(ItemUpdated, PathText, path, 0);

        [SupportedOSPlatform("windows")]
        private static unsafe void SetResources(string path, string what, params (ushort Type, ushort Id, byte[] Data)[] resources)
        {
            nint update = BeginUpdateResource(path, false);
            if (update == 0)
                throw new IOException($"The {what} of {Path.GetFileName(path)} can't be set (error {Marshal.GetLastPInvokeError()})");
            bool written = true;
            foreach ((ushort type, ushort id, byte[] data) in resources)
                fixed (byte* bytes = data)
                    written = written && UpdateResource(update, type, id, AnyLanguage, bytes, (uint)data.Length);
            if (!EndUpdateResource(update, !written) || !written)
                throw new IOException($"The {what} of {Path.GetFileName(path)} can't be set (error {Marshal.GetLastPInvokeError()})");
        }

        // The first three numbers of a version text; what isn't a number counts as 0.
        public static (ushort Major, ushort Minor, ushort Patch) Numbers(string version)
        {
            string[] parts = version.Split('.', '-', '+', ' ');
            ushort Part(int i) => i < parts.Length && ushort.TryParse(parts[i], out ushort number) ? number : (ushort)0;
            return (Part(0), Part(1), Part(2));
        }

        // A VS_VERSIONINFO resource.
        public static byte[] VersionInfo(string title, string version, int buildNumber, string fileName)
        {
            (ushort major, ushort minor, ushort patch) = Numbers(version);
            ushort build = (ushort)Math.Clamp(buildNumber, 0, ushort.MaxValue);
            byte[] numbers = new byte[52];
            uint high = (uint)major << 16 | minor, low = (uint)patch << 16 | build;
            uint[] values = { 0xFEEF04BD, 0x00010000, high, low, high, low, 0x3F, 0, 0x00040004, 1 };
            for (int i = 0; i < values.Length; i++)
                BinaryPrimitives.WriteUInt32LittleEndian(numbers.AsSpan(i * 4), values[i]);
            byte[] Text(string key, string value) => Block(key, Encoding.Unicode.GetBytes(value + "\0"), value.Length + 1, true);
            byte[] strings = Block("StringFileInfo", Array.Empty<byte>(), 0, true, Block("040904B0", Array.Empty<byte>(), 0, true,
                Text("FileDescription", title), Text("FileVersion", $"{major}.{minor}.{patch}.{build}"), Text("OriginalFilename", fileName),
                Text("ProductName", title), Text("ProductVersion", $"{version} ({buildNumber})")));
            byte[] translation = Block("VarFileInfo", Array.Empty<byte>(), 0, true, Block("Translation", new byte[] { 0x09, 0x04, 0xB0, 0x04 }, 4, false));
            return Block("VS_VERSION_INFO", numbers, numbers.Length, false, strings, translation);
        }

        // Length, value length and type, then the key, the value and the children, each on a 4-byte boundary.
        private static byte[] Block(string key, byte[] value, int valueLength, bool text, params byte[][] children)
        {
            using MemoryStream stream = new();
            void Pad()
            {
                while (stream.Length % 4 != 0)
                    stream.WriteByte(0);
            }
            stream.Write(new byte[6]);
            stream.Write(Encoding.Unicode.GetBytes(key + "\0"));
            Pad();
            stream.Write(value);
            foreach (byte[] child in children)
            {
                Pad();
                stream.Write(child);
            }
            byte[] block = stream.ToArray();
            BinaryPrimitives.WriteUInt16LittleEndian(block, (ushort)block.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(2), (ushort)valueLength);
            BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(4), text ? (ushort)1 : (ushort)0);
            return block;
        }

        [LibraryImport("kernel32", EntryPoint = "BeginUpdateResourceW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
        private static partial nint BeginUpdateResource(string fileName, [MarshalAs(UnmanagedType.Bool)] bool deleteExisting);

        [LibraryImport("kernel32", EntryPoint = "UpdateResourceW", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static unsafe partial bool UpdateResource(nint update, nint type, nint name, ushort language, byte* data, uint size);

        [LibraryImport("kernel32", EntryPoint = "EndUpdateResourceW", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool EndUpdateResource(nint update, [MarshalAs(UnmanagedType.Bool)] bool discard);

        [LibraryImport("shell32", StringMarshalling = StringMarshalling.Utf16)]
        private static partial void SHChangeNotify(int change, uint flags, string item, nint other);
    }
}
