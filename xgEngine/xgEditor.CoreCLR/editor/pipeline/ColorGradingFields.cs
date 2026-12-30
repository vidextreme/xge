// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;

namespace xgEditor.CoreCLR
{
    // What the Color Grading settings have on top of plain rows, in the Pipeline Editor and in moods: Import CDL, Export CDL and
    // Reset, and the two groups.
    internal static class ColorGradingFields
    {
        public const string TypeId = "xg.ColorGrading";

        private static bool _whiteBalanceOpen = true;
        private static bool _decisionOpen = true;

        // read: a setting's value now. write: stores several values as one change.
        public static void DrawButtons(Func<string, float[]?> read, Action<IReadOnlyDictionary<string, float[]>> write, Action reset)
        {
            using (Gui.Horizontal(EditorStyle.BarGap))
            {
                if (Gui.Button("Import CDL"))
                    FileDialog.OpenFile(path => ProjectService.Post(() => Import(path, write)), "Color Decision List", ColorDecision.Extensions);
                Gui.Tooltip("Sets Slope, Offset, Power and Saturation from a .cdl, .cc or .ccc file. The numbers are taken as made for ACEScct");
                if (Gui.Button("Export CDL"))
                    FileDialog.SaveFile(path => ProjectService.Post(() => Export(path, read)), "Color Decision List", ColorDecision.Extensions);
                Gui.Tooltip("Writes Slope, Offset, Power and Saturation, with All worked in, for ACEScct. Temperature and Tint aren't part of a CDL");
                if (Gui.Button("Reset"))
                    reset();
                Gui.Tooltip("Puts every Color Grading setting here back");
            }
        }

        // The header before a group's first setting. False when the group is closed.
        public static bool DrawGroup(string type, string setting)
        {
            if (type != TypeId)
                return true;
            bool balance = setting is "Temperature" or "Tint";
            ref bool open = ref (balance ? ref _whiteBalanceOpen : ref _decisionOpen);
            if (setting is "Temperature" or "Slope")
            {
                Gui.Foldout(balance ? "White Balance" : "Grade (ASC CDL)", ref open);
                Gui.InfoCard(balance ? ColorGradingCards.WhiteBalance : ColorGradingCards.Decision);
            }
            return open;
        }

        public static bool Import(string? path, Action<IReadOnlyDictionary<string, float[]>> write)
        {
            if (path is null)
                return false;
            try
            {
                List<ColorDecision> decisions = ColorDecision.Parse(File.ReadAllText(path));
                ColorDecision first = decisions[0];
                write(new Dictionary<string, float[]>
                {
                    ["Slope"] = [.. first.Slope, 1.0f],
                    ["Offset"] = [.. first.Offset, 0.0f],
                    ["Power"] = [.. first.Power, 1.0f],
                    ["Saturation"] = [first.Saturation],
                });
                string others = decisions.Count > 1 ? $", the first of {decisions.Count} corrections" : string.Empty;
                Debug.Log($"[Color Grading] Imported {path}{others}. Its numbers are taken as made for ACEScct");
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                Debug.LogError($"[Color Grading] Could not import {path}: {e.Message}");
                return false;
            }
        }

        public static bool Export(string? path, Func<string, float[]?> read)
        {
            if (path is null)
                return false;
            if (!Path.HasExtension(path))
                path += ".cdl";
            float[] slope = read("Slope") ?? [1.0f, 1.0f, 1.0f, 1.0f];
            float[] offset = read("Offset") ?? [0.0f, 0.0f, 0.0f, 0.0f];
            float[] power = read("Power") ?? [1.0f, 1.0f, 1.0f, 1.0f];
            ColorDecision decision = new()
            {
                Id = Path.GetFileNameWithoutExtension(path),
                Slope = [slope[0] * slope[3], slope[1] * slope[3], slope[2] * slope[3]],
                Offset = [offset[0] + offset[3], offset[1] + offset[3], offset[2] + offset[3]],
                Power = [power[0] * power[3], power[1] * power[3], power[2] * power[3]],
                Saturation = (read("Saturation") ?? [1.0f])[0],
            };
            try
            {
                File.WriteAllText(path, decision.Write(Path.GetExtension(path)));
                Debug.Log($"[Color Grading] Exported {path}, for ACEScct");
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Debug.LogError($"[Color Grading] Could not export {path}: {e.Message}");
                return false;
            }
        }
    }
}
