// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Help > About XGE: the startup splash's layout with the logo at the left, the engine's version, renderer,
    // audio backend and GitHub link, and the licenses of the libraries in xgEngine/3rdparty, the bundled .NET runtime and the fonts. Sizes are at 100% DPI.
    internal static class AboutDialog
    {
        private sealed record Library(string Name, string Version, string License, string Repository);

        private const string Id = "about_xge";
        private const string GitHub = "github.com/";
        private const string EngineRepository = "vidextreme/xge";
        private const string LogoPath = "../editor/splash-mark.png";
        private const float Width = 760.0f;
        private const float Height = 436.0f;
        private const float LogoWidth = 292.0f;
        private const float Pad = 26.0f;
        private const float ListTop = 154.0f;
        private const float HeadingHeight = 27.0f;
        private const float RowHeight = 41.0f;
        private const float BaseFontSize = 14.0f;
        // Noto Sans' line height per em: the kit sizes fonts by line, the splash by em.
        private const float LineHeight = 1.362f;

        private static readonly Color32 _background = new(29, 29, 29);
        private static readonly Color32 _logoBackground = new(21, 21, 21);
        private static readonly Color32 _alternate = new(39, 39, 39);
        private static readonly Color32 _hovered = new(45, 53, 66);
        private static readonly Color32 _divider = new(42, 42, 42);
        private static readonly Color32 _outline = new(58, 58, 58);
        private static readonly Color32 _chip = new(37, 37, 37);
        private static readonly Color32 _bright = new(230, 230, 230);
        private static readonly Color32 _license = new(200, 200, 200);
        private static readonly Color32 _dim = new(168, 168, 168);
        private static readonly Color32 _faint = new(138, 138, 138);
        private static readonly Color32 _link = new(96, 146, 220);

        private static readonly Library[] _libraries =
        [
            new("D3D12 Memory Allocator", "3.3.0", "MIT", "GPUOpen-LibrariesAndSDKs/D3D12MemoryAllocator"),
            new("Dear ImGui (docking)", "1.92.9 WIP", "MIT", "ocornut/imgui"),
            new("DejaVu Fonts", "", "Bitstream Vera", "dejavu-fonts/dejavu-fonts"),
            new("DirectX Shader Compiler", "1.9.2609", "NCSA / MIT / Microsoft", "microsoft/DirectXShaderCompiler"),
            new("DirectXMath", "June 2026", "MIT", "microsoft/DirectXMath"),
            new("FreeType", "2.13.3", "FTL or GPLv2", "freetype/freetype"),
            new("HarfBuzz", "15.2.0", "Old MIT", "harfbuzz/harfbuzz"),
            new("ICU Thai Word List", "", "Unicode 3.0", "unicode-org/icu"),
            new("Jolt Physics", "5.7.0", "MIT", "jrouwe/JoltPhysics"),
            new("miniaudio", "0.11.26", "Public Domain or MIT-0", "mackron/miniaudio"),
            new(".NET Runtime", "10.0.8", "MIT", "dotnet/runtime"),
            new("nlohmann/json", "3.12.0", "MIT", "nlohmann/json"),
            new("Noto Fonts", "", "OFL 1.1", "notofonts"),
            new("Recast Navigation", "b4acaf0", "zlib", "recastnavigation/recastnavigation"),
            new("SDL", "3.5.0", "zlib", "libsdl-org/SDL"),
            new("SheenBidi", "3.1.0", "Apache-2.0", "Tehreer/SheenBidi"),
            new("SMAA", "71c806a", "MIT", "iryoku/smaa"),
            new("stb (dxt, vorbis)", "1.13, 1.25", "MIT or Public Domain", "nothings/stb"),
            new("Tree-sitter", "", "MIT", "tree-sitter/tree-sitter"),
            new("Tree-sitter .NET Bindings", "1.3.0", "MIT", "mariusgreuel/tree-sitter-dotnet-bindings"),
            new("Tree-sitter C++ Grammar", "", "MIT", "tree-sitter/tree-sitter-cpp"),
            new("ufbx", "0.23.1", "MIT or Public Domain", "ufbx/ufbx"),
            new("volk", "1.4.363", "MIT", "zeux/volk"),
            new("Vulkan Headers", "1.4.363", "Apache-2.0 or MIT", "KhronosGroup/Vulkan-Headers"),
            new("Vulkan Memory Allocator", "3.5.0", "MIT", "GPUOpen-LibrariesAndSDKs/VulkanMemoryAllocator"),
            new("Yoga", "3.2.1", "MIT", "facebook/yoga"),
        ];

        private static MenuCommand? _menu;
        private static Texture? _logo;
        private static bool _open;
        private static bool _scrollToEnd;
        private static float _scale = 1.0f;

        public static void Install()
        {
            _menu?.Dispose();
            _menu = Menu.Add("Help/About XGE", () => Open());
        }

        public static void Open(bool scrollToEnd = false)
        {
            _open = true;
            _scrollToEnd = scrollToEnd;
        }

        public static void OnGUI()
        {
            if (_open)
            {
                _open = false;
                using (Gui.Font(FontStyle.Default, BaseFontSize))
                    _scale = MathF.Max(Gui.MeasureText("A").y / BaseFontSize, 1.0f);
                LoadLogo();
                Gui.OpenPopup(Id);
            }
            using var modal = Gui.CardModal(Id, new Vector2(Width, Height) * _scale);
            if (!modal.IsOpen)
            {
                _logo?.Dispose();
                _logo = null;
                return;
            }
            using (var top = Gui.Canvas("##about_top", new Vector2(Width, ListTop) * _scale))
            {
                top.Draw.PushClip(Area(0.0f, 0.0f, Width, Height), false);
                DrawLogo(top.Draw);
                DrawHeader(top.Draw);
                top.Draw.Rect(Area(0.0f, 0.0f, Width, Height), _outline);
                top.Draw.PopClip();
            }
            using (Gui.Horizontal(0.0f))
            {
                using (Gui.Canvas("##about_logo", new Vector2(LogoWidth + 1.0f, Height - ListTop - 1.0f) * _scale)) { }
                DrawLibraries();
            }
        }

        private static void LoadLogo()
        {
            _logo?.Dispose();
            _logo = null;
            if (ImageFile.LoadRGBA(LogoPath, out int width, out int height) is not byte[] pixels)
            {
                Debug.LogWarning($"[Editor] Could not load {LogoPath}");
                return;
            }
            int size = (int)MathF.Round(Height * _scale);
            if (size < height)
                pixels = IconImage.Shrink(pixels, ref width, ref height, size);
            _logo = new Texture(pixels, width, height);
        }

        private static void DrawLogo(Painter draw)
        {
            Fill(draw, 0.0f, 0.0f, Width, Height, _background);
            Fill(draw, 0.0f, 0.0f, LogoWidth, Height, _logoBackground);
            if (_logo is not null)
                draw.Image(_logo, Area(0.0f, 0.0f, LogoWidth, Height));
            Fill(draw, LogoWidth, 0.0f, 1.0f, Height, _divider);
            Text(draw, 10.0f, Height - 21.0f, 11.0f, _faint, "\u00A9 2026 John David Uy \u00B7 MIT");
        }

        private static void DrawHeader(Painter draw)
        {
            const float left = LogoWidth + Pad;
            float x = left;
            foreach (string letter in (ReadOnlySpan<string>)["x", "g", "e"])
                x += Text(draw, x, 5.0f, 46.0f, _bright, letter, FontStyle.Bold) + 4.0f;
            Text(draw, left, 66.0f, 13.0f, _dim, "Cross-Game Engine");

            x = left;
            foreach (string chip in (ReadOnlySpan<string>)[ScriptRuntime.EngineVersion, BuildConfig, ScriptRuntime.RendererLabel, Audio.BackendName])
            {
                if (chip.Length == 0)
                    continue;
                float width = Measure(11.0f, chip) + 12.0f;
                Fill(draw, x, 95.0f, width, 18.0f, _outline);
                Fill(draw, x + 1.0f, 96.0f, width - 2.0f, 16.0f, _chip);
                Text(draw, x + 6.0f, 96.0f, 11.0f, _bright, chip);
                x += width + 6.0f;
            }
            Link(draw, "##engine", Width - Pad - Measure(12.0f, GitHub + EngineRepository), 67.0f, 12.0f, EngineRepository);

            const float ruleLeft = LogoWidth + 1.0f;
            const float headingTop = ListTop - HeadingHeight;
            Fill(draw, ruleLeft, headingTop, Width - ruleLeft, 1.0f, _divider);
            Fill(draw, ruleLeft, ListTop - 1.0f, Width - ruleLeft, 1.0f, _divider);
            Text(draw, left, headingTop + 5.0f, 12.0f, _dim, "Third-Party Licenses");
            string count = _libraries.Length.ToString();
            Text(draw, Width - Pad - Measure(12.0f, count), headingTop + 5.0f, 12.0f, _dim, count);

            if (Gui.IconButton("##about_close", Icon.WinClose, new Vector2(Width - 30.0f, 8.0f) * _scale, 22.0f * _scale, _dim))
                Gui.CloseModal();
            Gui.Tooltip("Close (Esc)");
        }

        private static void DrawLibraries()
        {
            const float width = Width - LogoWidth - 1.0f;
            using var area = Gui.ScrollArea("##libraries", new Vector2(width - 1.0f, Height - ListTop - 1.0f) * _scale);
            if (!area.IsOpen)
                return;
            if (_scrollToEnd && Gui.ScrollMax.y > 0.0f)
            {
                _scrollToEnd = false;
                Gui.Scroll = Gui.ScrollMax;
            }
            using var rows = Gui.Canvas("##rows", new Vector2(0.0f, RowHeight * _libraries.Length * _scale));
            for (int i = 0; i < _libraries.Length; i++)
                DrawLibrary(rows.Draw, i, rows.Size.x / _scale);
        }

        private static void DrawLibrary(Painter draw, int index, float width)
        {
            Library library = _libraries[index];
            float y = index * RowHeight;
            const float left = Pad - 1.0f;
            const float right = Width - LogoWidth - 1.0f - Pad;
            bool hovered = (Gui.HitArea($"##row{index}", Area(0.0f, y, width, RowHeight)) & Result.Hovered) != 0;
            if (hovered || index % 2 == 1)
                Fill(draw, 0.0f, y, width, RowHeight, hovered ? _hovered : _alternate);
            float nameWidth = Text(draw, left, y + 3.0f, 13.0f, _bright, library.Name);
            Text(draw, left + nameWidth + 6.0f, y + 5.0f, 11.0f, _faint, library.Version);
            Text(draw, right - Measure(12.0f, library.License), y + 4.0f, 12.0f, _license, library.License);
            Link(draw, $"##link{index}", left, y + 21.0f, 11.0f, library.Repository);
        }

        private static void Link(Painter draw, string id, float x, float y, float size, string repository)
        {
            string text = GitHub + repository;
            Rect area = Area(x, y, Measure(size, text), size * LineHeight);
            Result result = Gui.HitArea(id, area);
            Text(draw, x, y, size, _link, text);
            if ((result & Result.Hovered) != 0)
            {
                Gui.SetMouseCursor(MouseCursor.Hand);
                draw.Line(new Vector2(area.min.x, area.max.y - 1.0f), new Vector2(area.max.x, area.max.y - 1.0f), _link);
            }
            if (result.Clicked())
                FileManager.OpenLink("https://" + text);
        }

#if DEBUG
        private const string BuildConfig = "Debug";
#else
        private const string BuildConfig = "Release";
#endif

        // Sizes and positions below are at 100% DPI; Text and Measure use and return them too.
        private static Rect Area(float x, float y, float width, float height) => Rect.FromXYWH(x * _scale, y * _scale, width * _scale, height * _scale);

        private static void Fill(Painter draw, float x, float y, float width, float height, Color32 color) => draw.RectFilled(Area(x, y, width, height), color);

        private static float Text(Painter draw, float x, float y, float size, Color32 color, string text, FontStyle style = FontStyle.Default)
        {
            using (Gui.Font(style, size * LineHeight))
            {
                draw.Text(new Vector2(MathF.Round(x * _scale), MathF.Round(y * _scale)), color, text);
                return Gui.MeasureText(text).x / _scale;
            }
        }

        private static float Measure(float size, string text)
        {
            using (Gui.Font(FontStyle.Default, size * LineHeight))
                return Gui.MeasureText(text).x / _scale;
        }
    }
}
