// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The Archetype Driver card: the archetype picker, Hidden, and Edit Archetype, which opens the archetype in the
    // Archetype Editor. One picker per actor (it keeps the search text).
    public sealed class ArchetypeDriverDataEditor : IComponentDataEditor
    {
        private const float RowHeight = 22.0f;

        private readonly Dictionary<ulong, AssetPicker> _pickers = new();
        private readonly Dictionary<string, (DateTime Written, ArchetypePhysics Physics)> _physics = new();

        public string DataType => typeof(ArchetypeDriverData).FullName!;

        public object OnGUI(ActorID actor, object data)
        {
            ArchetypeDriverData driver = data is ArchetypeDriverData own ? own : (ArchetypeDriverData)(TypeBridge.Convert(data, typeof(ArchetypeDriverData)) ?? default(ArchetypeDriverData));
            bool changed = false;
            if (!_pickers.TryGetValue(actor.Value, out AssetPicker? picker))
            {
                picker = new AssetPicker();
                _pickers[actor.Value] = picker;
            }
            string guid = driver.Archetype.ToString();
            if (picker.Field("archetype", "Archetype", "archetype", ref guid))
            {
                driver.Archetype = AssetReference.FromText(guid);
                changed = true;
            }
            bool hidden = (driver.Flags & ArchetypeDriverFlags.Hidden) != 0;
            if (Gui.Checkbox("Hidden", ref hidden))
            {
                driver.Flags = hidden ? driver.Flags | ArchetypeDriverFlags.Hidden : driver.Flags & ~ArchetypeDriverFlags.Hidden;
                changed = true;
            }
            Gui.Tooltip("Stop drawing the archetype (its Composition Actors stay)");

            string? path = string.IsNullOrEmpty(guid) ? null : ProjectService.Assets?.PathOf(guid);
            bool usable = path is not null && !EngineAssets.IsEnginePath(path);
            string tip = path is null
                ? string.IsNullOrEmpty(guid) ? "Pick an archetype first" : "The archetype's file is missing"
                : $"Open {path} in the Archetype Editor";
            if (path is not null)
                DrawBodies(path);
            Gui.Space(2.0f);
            float width = MathF.Max(Gui.AvailableSize.x, 120.0f);
            using (var canvas = Gui.Canvas("##edit_archetype", new Vector2(width, RowHeight)))
            {
                if (ToggleButton.Draw(canvas.Draw, "##edit", Rect.FromXYWH(0.0f, 0.0f, width, RowHeight), Icon.Blocks, Style.Color(StyleColor.IconWarning),
                        "Edit Archetype", null, tip, false, usable, ToggleDot.None).Clicked() && usable)
                    ArchetypeEditorPanel.Open(path!);
            }

            if (!changed)
                return data;
            return data is ArchetypeDriverData ? driver : TypeBridge.Convert(driver, data.GetType()) ?? data;
        }

        // The physics bodies the archetype's Objects make, read-only.
        private void DrawBodies(string path)
        {
            if (ProjectService.Assets?.FullPath(path) is not string full || !File.Exists(full))
                return;
            DateTime written = File.GetLastWriteTimeUtc(full);
            if (!_physics.TryGetValue(path, out var cached) || cached.Written != written)
            {
                ArchetypePhysics physics = new();
                try
                {
                    physics = ArchetypePhysics.Of(ArchetypeAsset.Read(full));
                }
                catch (Exception e) when (e is IOException or System.Text.Json.JsonException or InvalidDataException or UnauthorizedAccessException)
                {
                }
                _physics[path] = cached = (written, physics);
            }
            for (int b = 0; b < cached.Physics.Bodies.Count; b++)
            {
                ArchetypeBodyGroup body = cached.Physics.Bodies[b];
                string names = string.Join(", ", body.Nodes.Select(n => cached.Physics.Nodes[n].Name));
                Gui.PropertyLabel($"Body {b + 1}", $"{body.Motion}: {names}");
                Gui.Tooltip($"{PhysicsProjectSettings.Active.LayerName(body.Layer)} layer: {names}. Edit the archetype to change it.");
            }
        }
    }
}
