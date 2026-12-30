// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Colours, chips, pills and small glyphs shared by the Kits panel, its dialogs and the Navigator's kit tree.
    internal static class KitGui
    {
        public static readonly Color32 FolderColor = new(80, 196, 182, 255);
        public static readonly Color32 DllColor = new(170, 132, 230, 255);
        public static readonly Color32 GitColor = new(150, 154, 162, 255);
        public static readonly Color32 ScriptModuleColor = new(224, 144, 74, 255);
        public static readonly Color32 EditorColor = new(222, 164, 72, 255);
        public static readonly Color32 RuntimeColor = new(110, 170, 230, 255);
        public static readonly Color32 ActiveColor = new(90, 170, 100, 255);
        public static readonly Color32 PausedColor = new(140, 140, 140, 255);
        public static readonly Color32 FutureColor = new(80, 80, 80, 255);
        public static readonly Color32 ErrorColor = new(220, 90, 80, 255);
        public static readonly Color32 ErrorText = new(230, 110, 100, 255);
        public static readonly Color32 WarnColor = new(240, 190, 90, 255);
        public static readonly Color32 OkColor = new(110, 190, 120, 255);
        public static readonly Color32 WellColor = new(26, 26, 26, 255);

        public const float Row = 22.0f;

        public static float LabelWidth(float width) => MathF.Max(92.0f, MathF.Round(width * 0.4f));

        public static Color32 StateColor(KitState state) => state switch
        {
            KitState.Paused => PausedColor,
            KitState.Error => ErrorColor,
            KitState.Future => FutureColor,
            _ => ActiveColor,
        };

        public static Icon SourceIcon(KitType type) => type switch
        {
            KitType.Dll => Icon.Blocks,
            KitType.Git => Icon.Branch,
            _ => Icon.Folder,
        };

        // The platform colour of a .xgk (amber Editor, blue Runtime), or null when it isn't one of a kit's assemblies.
        public static Color32? AssemblyColorOf(string relPath, string fullPath)
        {
            if (KitService.KitOf(relPath) is not Kit kit)
                return null;
            string full = Path.GetFullPath(fullPath);
            KitAssemblyInfo? assembly = kit.Assemblies.FirstOrDefault(a => string.Equals(Path.GetFullPath(a.File), full, StringComparison.OrdinalIgnoreCase));
            return assembly is null ? null : assembly.Assembly.IsEditor ? EditorColor : RuntimeColor;
        }

        public static Color32 KitColor(Kit kit) => kit.IsScriptModule ? ScriptModuleColor : SourceColor(kit.Entry.Type);

        // The kit's main icon: an upright puzzle piece behind a solid tile in the bottom-right corner whose dark glyph
        // gives the type (folder, lock for a DLL, module tree for a script-module DLL); Git kits stay a branch.
        public static void KitIcon(Painter draw, Kit kit, Vector2 center, float size, Color32? color = null)
        {
            Color32 tint = color ?? KitColor(kit);
            if (kit.IsGit)
            {
                draw.Icon(Icon.Branch, center, size, tint);
                return;
            }
            float unit = size / 24.0f;
            Vector2 origin = center - new Vector2(size * 0.5f, size * 0.5f);
            draw.Icon(Icon.PuzzleUpright, origin + new Vector2(10.5f * unit, 12.0f * unit), size, tint);
            Color32 ink = new(30, 30, 30, 255);
            Vector2 outerMin = new(MathF.Floor(origin.x + 10.0f * unit), MathF.Floor(origin.y + 10.0f * unit));
            Vector2 tileMax = new(MathF.Ceiling(origin.x + 24.0f * unit), MathF.Ceiling(origin.y + 24.0f * unit));
            float edge = MathF.Max(1.0f, MathF.Round(1.2f * unit));
            draw.RectFilled(new Rect(outerMin, tileMax), ink, 3.5f * unit);
            Rect tile = new(outerMin + new Vector2(edge, edge), tileMax);
            draw.RectFilled(tile, tint, 2.8f * unit);
            Vector2 mid = tile.Center;
            float glyph = tile.Width * 0.72f;
            if (kit.IsScriptModule)
            {
                float r = MathF.Max(glyph * 0.17f, 1.1f);
                Vector2 top = mid + new Vector2(0.0f, -glyph * 0.3f);
                Vector2 left = mid + new Vector2(-glyph * 0.3f, glyph * 0.3f);
                Vector2 right = mid + new Vector2(glyph * 0.3f, glyph * 0.3f);
                float thick = MathF.Max(1.0f, glyph * 0.12f);
                draw.Line(top, left, ink, thick);
                draw.Line(top, right, ink, thick);
                draw.CircleFilled(top, r, ink);
                draw.CircleFilled(left, r, ink);
                draw.CircleFilled(right, r, ink);
            }
            else
            {
                draw.Icon(kit.IsDll ? Icon.Lock : Icon.Folder, mid, glyph, ink);
            }
        }

        public static Color32 SourceColor(KitType type) => type switch
        {
            KitType.Dll => DllColor,
            KitType.Git => GitColor,
            _ => FolderColor,
        };

        public static string SourceTag(KitType type) => type switch
        {
            KitType.Dll => "DLL",
            KitType.Git => "GIT",
            _ => "SRC",
        };

        public static string PlatformText(KitPlatform platform) => platform switch
        {
            KitPlatform.Editor => "Editor",
            KitPlatform.Both => "Editor + Runtime",
            _ => "Runtime",
        };

        public static float TextY(float top, float height) => MathF.Round(top + (height - Gui.MeasureText("Ag").y) * 0.5f);

        // A dim rounded chip; x is its left edge, or its right edge when alignRight. Returns its width.
        public static float Chip(Painter draw, string text, float x, float cy, bool alignRight = false, Color32? color = null)
        {
            Vector2 size = Gui.MeasureText(text);
            float width = size.x + 10.0f;
            float left = alignRight ? x - width : x;
            Rect rect = Rect.FromXYWH(left, cy - 8.0f, width, 16.0f);
            Color32 text32 = color ?? Style.Color(StyleColor.TextDim);
            draw.RectFilled(rect, color is Color32 c ? new Color32(c.r, c.g, c.b, 38) : new Color32(255, 255, 255, 16), 3.0f);
            draw.Text(new Vector2(left + 5.0f, MathF.Round(cy - size.y * 0.5f)), text32, text);
            return width;
        }

        // The E or R pill; right is its right edge. Returns its left edge.
        public static float Pill(Painter draw, KitPlatform platform, float right, float cy)
        {
            bool editor = platform == KitPlatform.Editor;
            string text = editor ? "E" : "R";
            Rect rect = Rect.FromXYWH(right - 15.0f, cy - 7.0f, 15.0f, 14.0f);
            Color32 color = editor ? EditorColor : RuntimeColor;
            draw.RectFilled(rect, new Color32(color.r, color.g, color.b, 50), 3.0f);
            draw.Rect(rect, new Color32(color.r, color.g, color.b, 150), 3.0f);
            using (Gui.Font(FontStyle.Bold))
            {
                Vector2 size = Gui.MeasureText(text);
                draw.Text(new Vector2(MathF.Round(rect.Center.x - size.x * 0.5f), MathF.Round(rect.Center.y - size.y * 0.5f)), color, text);
            }
            return rect.min.x;
        }

        // Pills for a platform (both for Both), right to left. Returns the left edge.
        public static float Pills(Painter draw, KitPlatform platform, float right, float cy)
        {
            if (platform == KitPlatform.Both)
                return Pill(draw, KitPlatform.Editor, Pill(draw, KitPlatform.Runtime, right, cy) - 3.0f, cy);
            return Pill(draw, platform, right, cy);
        }

        public static void Dot(Painter draw, Vector2 center, Color32 color, float radius = 4.0f) => draw.CircleFilled(center, radius, color);

        public static void Minus(Painter draw, Vector2 c, Color32 color) => draw.Line(new Vector2(c.x - 4.0f, c.y), new Vector2(c.x + 4.0f, c.y), color, 1.5f);

        public static void Plus(Painter draw, Vector2 c, Color32 color)
        {
            draw.Line(new Vector2(c.x - 4.0f, c.y), new Vector2(c.x + 4.0f, c.y), color, 1.5f);
            draw.Line(new Vector2(c.x, c.y - 4.0f), new Vector2(c.x, c.y + 4.0f), color, 1.5f);
        }

        public static void Check(Painter draw, Vector2 c, Color32 color)
        {
            draw.Line(new Vector2(c.x - 4.0f, c.y), new Vector2(c.x - 1.0f, c.y + 3.0f), color, 1.6f);
            draw.Line(new Vector2(c.x - 1.0f, c.y + 3.0f), new Vector2(c.x + 4.5f, c.y - 3.5f), color, 1.6f);
        }

        public static void Cross(Painter draw, Vector2 c, Color32 color)
        {
            draw.Line(new Vector2(c.x - 3.5f, c.y - 3.5f), new Vector2(c.x + 3.5f, c.y + 3.5f), color, 1.5f);
            draw.Line(new Vector2(c.x - 3.5f, c.y + 3.5f), new Vector2(c.x + 3.5f, c.y - 3.5f), color, 1.5f);
        }

        public static void Chevron(Painter draw, Vector2 c, bool open, Color32 color)
        {
            if (open)
            {
                draw.Line(new Vector2(c.x - 4.0f, c.y - 2.0f), new Vector2(c.x, c.y + 2.0f), color, 1.5f);
                draw.Line(new Vector2(c.x, c.y + 2.0f), new Vector2(c.x + 4.0f, c.y - 2.0f), color, 1.5f);
            }
            else
            {
                draw.Line(new Vector2(c.x - 2.0f, c.y - 4.0f), new Vector2(c.x + 2.0f, c.y), color, 1.5f);
                draw.Line(new Vector2(c.x + 2.0f, c.y), new Vector2(c.x - 2.0f, c.y + 4.0f), color, 1.5f);
            }
        }

        public static void Ellipsis(Painter draw, Vector2 c, Color32 color)
        {
            for (int i = -1; i <= 1; i++)
                draw.CircleFilled(new Vector2(c.x + i * 4.0f, c.y), 1.2f, color);
        }

        // A label that breaks into lines at spaces to stay inside the panel.
        public static void WrappedLabel(string text)
        {
            float width = MathF.Max(Gui.AvailableSize.x, 40.0f);
            string line = string.Empty;
            foreach (string word in text.Split(' '))
            {
                string longer = line.Length == 0 ? word : line + " " + word;
                if (line.Length > 0 && Gui.MeasureText(longer).x > width)
                {
                    Gui.Label(line);
                    line = word;
                }
                else
                {
                    line = longer;
                }
            }
            Gui.Label(line);
        }

        // A row with a label and one of two choices, the chosen one lit. Texts too long for halves share the width by their
        // length, or take a line each when that is too narrow as well. Returns whether the choice changed.
        public static bool ChoiceRow(string id, string label, float labelWidth, ref bool second, (string Text, string Tooltip, bool Enabled) first,
            (string Text, string Tooltip, bool Enabled) other)
        {
            bool before = second;
            float width = MathF.Max(Gui.AvailableSize.x - labelWidth, 20.0f);
            float firstText = Gui.MeasureText(first.Text).x + 14.0f, otherText = Gui.MeasureText(other.Text).x + 14.0f;
            float half = MathF.Floor((width - 2.0f) * 0.5f);
            bool stacked = firstText + otherText + 2.0f > width;
            using (Gui.Horizontal(0.0f))
            {
                LabelCell("##l_" + id, label, labelWidth);
                using var canvas = Gui.Canvas("##c_" + id, new Vector2(0.0f, stacked ? Row * 2.0f + 2.0f : Row));
                width = canvas.Bounds.Width;
                half = stacked ? width : MathF.Max(firstText, otherText) <= half ? MathF.Floor((width - 2.0f) * 0.5f)
                    : MathF.Floor((width - 2.0f) * firstText / (firstText + otherText));
                Rect otherRect = stacked ? Rect.FromXYWH(0.0f, Row + 2.0f, width, Row) : Rect.FromXYWH(half + 2.0f, 0.0f, width - half - 2.0f, Row);
                if (ToggleButton.Draw(canvas.Draw, "##a_" + id, Rect.FromXYWH(0.0f, 0.0f, half, Row), Icon.None, null, first.Text, null, first.Tooltip, !second, first.Enabled, ToggleDot.Radio).Clicked() && first.Enabled)
                    second = false;
                if (ToggleButton.Draw(canvas.Draw, "##b_" + id, otherRect, Icon.None, null, other.Text, null, other.Tooltip, second, other.Enabled, ToggleDot.Radio).Clicked() && other.Enabled)
                    second = true;
            }
            return second != before;
        }

        // Who gets a new kit: the project, or this person in every project (editor assemblies only).
        public static bool AddForRow(float labelWidth, ref bool user, bool editorOnly)
        {
            user &= editorOnly;
            return ChoiceRow("add_for", "Add For", labelWidth, ref user,
                ("This Project", "Everyone on the project gets it in their kit list", true),
                ("Me, All Projects", editorOnly ? "Only you get it, in every project you open" : "Runtime kits ship with the game, so they belong to the project", editorOnly));
        }

        // The inset well of a picker or text field.
        public static void Well(Painter draw, Rect rect, bool hovered, bool active)
        {
            draw.RectFilled(rect, hovered ? new Color32(32, 32, 32, 255) : WellColor, 2.0f);
            draw.Line(new Vector2(rect.min.x + 1.0f, rect.max.y - 0.5f), new Vector2(rect.max.x - 1.0f, rect.max.y - 0.5f), new Color32(56, 56, 56, 255));
            if (active)
                draw.Rect(rect, Style.Color(StyleColor.Accent), 2.0f);
        }

        // A small square button with a drawn glyph (minus, plus, ...).
        public static bool GlyphButton(Painter draw, string id, Rect rect, Action<Painter, Vector2, Color32> glyph, string tooltip, bool enabled = true)
        {
            Result result = ToggleButton.Draw(draw, id, rect, Icon.None, null, null, null, tooltip, false, enabled, ToggleDot.None);
            glyph(draw, rect.Center, enabled ? Style.Color(StyleColor.Text) : Style.Color(StyleColor.TextDim));
            return enabled && result.Clicked();
        }

        // The dim label column of a custom property row.
        public static void LabelCell(string id, string label, float width, float height = Row)
        {
            using var canvas = Gui.Canvas(id, new Vector2(width, height));
            canvas.Draw.Text(new Vector2(0.0f, TextY(0.0f, Row)), Style.Color(StyleColor.TextDim), label);
        }

        public static void Message(string id, string text, Color32 color, Icon icon = Icon.Warning)
        {
            using var canvas = Gui.Canvas(id, new Vector2(0.0f, 20.0f));
            canvas.Draw.Icon(icon, new Vector2(8.0f, 10.0f), 12.0f, color);
            canvas.Draw.Text(new Vector2(19.0f, TextY(0.0f, 20.0f)), color, text);
        }

        public static string Fit(string text, float width)
        {
            if (Gui.MeasureText(text).x <= width)
                return text;
            string shown = text;
            while (shown.Length > 2 && Gui.MeasureText(shown + "…").x > width)
                shown = shown[..^1];
            return shown + "…";
        }

        // Cuts the start instead, so the end of a path stays visible.
        public static string FitStart(string text, float width)
        {
            if (Gui.MeasureText(text).x <= width)
                return text;
            string shown = text;
            while (shown.Length > 2 && Gui.MeasureText("…" + shown).x > width)
                shown = shown[1..];
            return "…" + shown;
        }
    }
}
