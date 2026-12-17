// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Prefab colours: which layer a value comes from (instance amber, variant violet, nested teal), the prefab itself
    // (rose) and added/removed actors.
    public static class PrefabStyle
    {
        public static readonly Color32 Prefab = new(232, 100, 154, 255);
        public static readonly Color32 Instance = new(240, 184, 74, 255);
        public static readonly Color32 Variant = new(180, 140, 240, 255);
        public static readonly Color32 Nested = new(79, 200, 192, 255);
        public static readonly Color32 Added = new(110, 200, 120, 255);
        public static readonly Color32 Removed = new(230, 96, 96, 255);
        public static readonly Color32 Broken = new(230, 96, 96, 255);

        public static Color32 Of(PrefabLayer layer) => layer switch
        {
            PrefabLayer.Instance => Instance,
            PrefabLayer.Variant => Variant,
            PrefabLayer.Nested => Nested,
            _ => Prefab,
        };

        public static string NameOf(PrefabLayer layer) => layer switch
        {
            PrefabLayer.Instance => "Here",
            PrefabLayer.Variant => "Variant",
            PrefabLayer.Nested => "Nested",
            _ => "Prefab",
        };

        public static Color32 Fade(Color32 color, byte alpha) => new(color.r, color.g, color.b, alpha);

        // A rounded chip with text, returns its width.
        public static float Chip(Painter draw, Vector2 position, float height, string text, Color32 color, bool filled = false)
        {
            Vector2 size = Gui.MeasureText(text);
            Rect rect = Rect.FromXYWH(position.x, position.y, size.x + 12.0f, height);
            draw.RectFilled(rect, Fade(color, filled ? (byte)70 : (byte)34), height * 0.5f);
            draw.Rect(rect, Fade(color, 150), height * 0.5f);
            draw.Text(new Vector2(position.x + 6.0f, MathF.Round(position.y + (height - size.y) * 0.5f)), filled ? Style.Color(StyleColor.TextSelected) : color, text);
            return rect.Width;
        }

        public static string ValueText(JsonNode? value)
        {
            if (value is null)
                return "(none)";
            if (value is JsonArray array && array.All(v => v is JsonValue))
                return string.Join(", ", array.Select(v => ValueText(v)));
            if (value is JsonObject json && json["value"] is JsonNode inner && json.Count <= 2)
                return ValueText(inner);
            if (value is JsonValue scalar && scalar.TryGetValue(out double number))
                return number.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
            string text = value is JsonValue plain && plain.TryGetValue(out string? s) ? s : value.ToJsonString();
            return text.Length > 40 ? text[..40] + "..." : text;
        }
    }

    // The Inspector's prefab marks on field rows: a 2 px strip in the colour of the layer that set the value, a faint
    // tint and a ◆ notch on values this instance overrides (click reverts, hover shows the chain of values, right-click
    // offers Apply to each prefab of the chain and Revert), and the "Overrides only" lens.
    public sealed class PrefabOverlay : IPropertyRowDecorator
    {
        private const string MenuId = "##prefab_field_menu";
        private static readonly PrefabOverlay _decorator = new();

        private static PrefabInstance? _instance;
        private static string _path = string.Empty;
        private static string _component = string.Empty;
        private static string _prefix = string.Empty;
        private static (PrefabInstance Instance, string Path, string Component, string Field)? _menu;
        private static Vector2 _menuAt;
        private static bool _openMenu;
        private static int _hookFrames;

        // Shows only the cards (and rows) this instance changes.
        public static bool Lens { get; set; }

        public static PrefabInstance? Instance => _instance;
        public static string Path => _path;

        // Starts marking rows for an actor (null instance = nothing to mark).
        public static void BeginActor(ActorID actor)
        {
            _instance = PrefabInstances.Of(actor);
            _path = _instance?.PathOf(actor) ?? string.Empty;
            if (_instance is not null && _path.Length == 0)
                _instance = null;
            EditorGUI.RowDecorator = _instance is not null ? _decorator : null;
            _component = string.Empty;
            _prefix = string.Empty;
        }

        public static void BeginComponent(ActorID actor, object component)
        {
            _component = _instance is not null ? PrefabInstances.ComponentId(actor, component) ?? string.Empty : string.Empty;
            _prefix = string.Empty;
        }

        public static void BeginData(int index) => _prefix = $"data[{index}].";

        public static void EndData() => _prefix = string.Empty;

        public static void End()
        {
            EditorGUI.RowDecorator = null;
            _instance = null;
        }

        // Whether the lens hides a component card (no override touches it).
        public static bool HiddenByLens(ActorID actor, object component)
        {
            if (!Lens || _instance is not { } instance)
                return false;
            string id = component is Transform ? PrefabResolved.TransformComponent : PrefabInstances.ComponentId(actor, component) ?? string.Empty;
            return !instance.OverridesOf(_path).Any(o => string.Equals(o.Component, id, StringComparison.OrdinalIgnoreCase)
                || o.Op is PrefabOps.Add && string.Equals(o.NewComponent?.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        public bool Decorate(SerializedProperty property, Rect row, bool rightClicked)
        {
            string path = property.PropertyPath;
            int cut = path.IndexOfAny(new[] { '.', '[' });
            string field = _prefix + (cut > 0 ? path[..cut] : path);
            return Row(row, _component, field, rightClicked);
        }

        // Marks one row (the Transform card calls it with component "transform" and position/rotation/scale).
        public static bool Row(Rect row, string component, string field, bool rightClicked)
        {
            if (_instance is not { } instance || component.Length == 0)
                return false;
            PrefabResolved resolved = instance.Current;
            Func<PrefabOverride, bool> match = PrefabInstances.FieldMatch(_path, component, field);
            bool own = instance.Overrides.Any(match);
            PrefabLayer? layer = own ? PrefabLayer.Instance : resolved.LayerOf(_path, component, field);
            bool locked = resolved.IsLocked(_path, component, field);
            bool parameter = resolved.IsParameter(_path, component, field);
            Painter draw = Gui.Draw;
            if (layer is PrefabLayer shown && shown != PrefabLayer.Base)
            {
                Color32 color = PrefabStyle.Of(shown);
                draw.RectFilled(Rect.FromXYWH(row.min.x - 5.0f, row.min.y + 1.0f, 2.0f, row.Height - 2.0f), color);
                if (own)
                    draw.RectFilled(Rect.FromXYWH(row.min.x + row.Width * 0.42f, row.min.y, row.Width * 0.58f, row.Height), PrefabStyle.Fade(color, 22), 3.0f);
            }
            if (parameter)
                draw.CircleFilled(new Vector2(row.min.x - 2.0f, row.min.y + 4.0f), 2.0f, PrefabStyle.Prefab);
            if (locked)
                draw.Icon(Icon.Lock, new Vector2(row.max.x - 20.0f, row.min.y + row.Height * 0.5f), 10.0f, Style.Color(StyleColor.TextDim));
            if (own)
            {
                Vector2 c = new(row.max.x - 6.0f, row.min.y + row.Height * 0.5f);
                Result hit;
                using (Gui.Id(component + "|" + field))
                    hit = Gui.HitArea("##prefab_notch", Rect.FromCenterSize(c, new Vector2(12.0f, 14.0f)));
                float r = hit.Hovered() ? 5.0f : 4.0f;
                Color32 color = PrefabStyle.Instance;
                draw.TriangleFilled(new Vector2(c.x, c.y - r), new Vector2(c.x + r, c.y), new Vector2(c.x - r, c.y), color);
                draw.TriangleFilled(new Vector2(c.x - r, c.y), new Vector2(c.x + r, c.y), new Vector2(c.x, c.y + r), color);
                Gui.Tooltip(ChainText(resolved, _path, component, field) + "\nClick to revert; right-click to apply");
                if (hit.Clicked())
                {
                    PrefabInstances.Revert(instance, match);
                    return true;
                }
            }
            else if (layer is PrefabLayer from && from != PrefabLayer.Base && Gui.MousePosition.y >= row.min.y && Gui.MousePosition.y < row.max.y
                && Gui.MousePosition.x >= row.min.x - 6.0f && Gui.MousePosition.x < row.min.x)
            {
                using (Gui.Id(component + "|" + field))
                    Gui.HitArea("##prefab_strip", Rect.FromXYWH(row.min.x - 6.0f, row.min.y, 5.0f, row.Height));
                Gui.Tooltip(ChainText(resolved, _path, component, field));
            }
            if (rightClicked && own)
            {
                _menu = (instance, _path, component, field);
                _menuAt = Gui.MousePosition;
                _openMenu = true;
                return true;
            }
            return false;
        }

        // "Prefab: 100 -> Variant: 120 -> Here: 150".
        public static string ChainText(PrefabResolved resolved, string path, string component, string field)
        {
            IReadOnlyList<PrefabFieldValue> chain = resolved.Chain(path, component, field);
            if (chain.Count == 0)
                return "Set here";
            return string.Join(" -> ", chain.Select(v => $"{PrefabStyle.NameOf(v.Layer)}{(v.Prefab.Length > 0 && v.Layer != PrefabLayer.Instance ? " (" + PrefabCache.NameOf(v.Prefab) + ")" : string.Empty)}: {PrefabStyle.ValueText(v.Value)}"));
        }

        // The field menu (Apply to each prefab of the chain, Revert); drawn by the Inspector after the cards.
        public static void OnGUI()
        {
            if (_openMenu)
            {
                _openMenu = false;
                Gui.OpenPopup(MenuId);
            }
            using var popup = Gui.Popup(MenuId, _menuAt, new Vector2(240.0f, 0.0f), 4.0f);
            if (!popup.IsOpen || _menu is not { } menu)
                return;
            Func<PrefabOverride, bool> match = PrefabInstances.FieldMatch(menu.Path, menu.Component, menu.Field);
            List<PrefabOverride> entries = menu.Instance.Overrides.Where(match).ToList();
            using (Gui.Font(FontStyle.Bold))
                Gui.Label(menu.Field);
            foreach (string guid in PrefabInstances.ApplyTargets(menu.Instance))
            {
                string? why = entries.Select(e => PrefabInstances.ApplyBlockedReason(menu.Instance, e, guid)).FirstOrDefault(r => r is not null);
                using (Gui.Disabled(why is not null))
                {
                    if (Gui.Button($"Apply to {PrefabCache.NameOf(guid)}"))
                    {
                        PrefabInstances.Apply(menu.Instance, entries, guid);
                        Gui.ClosePopup();
                    }
                }
                Gui.Tooltip(why ?? "Write this value into the prefab; every instance gets it");
            }
            if (Gui.Button("Revert"))
            {
                PrefabInstances.Revert(menu.Instance, match);
                Gui.ClosePopup();
            }
        }

        // XG_UI_TEST_PREFAB_FIELD=<field>: opens the field menu for the first override of that field 90 draws in.
        public static void UpdateHook(Rect at)
        {
            string? hook = Environment.GetEnvironmentVariable("XG_UI_TEST_PREFAB_FIELD");
            if (hook is null || _instance is not { } instance || _hookFrames < 0 || ++_hookFrames != 90)
                return;
            _hookFrames = -1;
            if (instance.Overrides.FirstOrDefault(o => o.Op == PrefabOps.Set && string.Equals(o.Target, _path, StringComparison.OrdinalIgnoreCase) && o.Field.StartsWith(hook, StringComparison.Ordinal)) is not { } entry)
            {
                Debug.LogWarning($"[Prefabs] Field hook: no override of {hook} on {_path}");
                return;
            }
            _menu = (instance, _path, entry.Component, entry.Field);
            _menuAt = at.min;
            _openMenu = true;
            Debug.Log($"[Prefabs] Field menu {entry.Field}: {ChainText(instance.Current, _path, entry.Component, entry.Field)}");
        }
    }

    // The prefab bar under an instance actor's name in the Inspector: the prefab chain (click selects the asset), the
    // member's layer, the overrides chip (opens a flyout listing every change with Apply/Revert), the lens and a menu.
    public static class PrefabBar
    {
        private const string OverridesId = "##prefab_overrides";
        private const string MenuId = "##prefab_menu";
        private const float Height = 20.0f;

        private static Vector2 _flyoutAt;
        private static Vector2 _menuAt;
        private static int _hookFrames;

        public static void Draw(ActorID actor)
        {
            if (PrefabInstances.Of(actor) is not { } instance || instance.PathOf(actor) is not string path)
                return;
            PrefabResolvedActor? resolved = instance.Current.Find(path);
            bool root = actor.Value == instance.Root.Value;
            int overrides = instance.Overrides.Count;
            Gui.Space(2.0f);
            float width = MathF.Max(Gui.AvailableSize.x, 120.0f);
            string chip = overrides == 0 ? "No overrides" : overrides == 1 ? "1 override" : $"{overrides} overrides";
            float chipWidth = Gui.MeasureText(chip).x + 22.0f;
            float needed = 30.0f + PrefabInstances.ApplyTargets(instance).Sum(g => Gui.MeasureText(PrefabCache.NameOf(g)).x + 16.0f)
                + (root ? 0.0f : 110.0f) + chipWidth + Height * 2.0f + 20.0f;
            bool twoRows = needed > width;
            float barHeight = twoRows ? Height * 2.0f + 8.0f : Height + 6.0f;
            using var canvas = Gui.Canvas("##prefab_bar", new Vector2(width, barHeight));
            Painter draw = canvas.Draw;
            Rect bar = Rect.FromXYWH(0.0f, 0.0f, width, barHeight);
            draw.RectFilled(bar, PrefabStyle.Fade(PrefabStyle.Prefab, 20), 4.0f);
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, 3.0f, bar.Height), instance.IsBroken ? PrefabStyle.Broken : PrefabStyle.Prefab, 1.5f);
            float x = 9.0f;
            float y = 3.0f;
            draw.Icon(Icon.Prefab, new Vector2(x + 7.0f, y + Height * 0.5f), 14.0f, PrefabStyle.Prefab);
            x += 18.0f;
            List<string> chain = PrefabInstances.ApplyTargets(instance);
            chain.Reverse();
            for (int i = 0; i < chain.Count; i++)
            {
                string guid = chain[i];
                string name = PrefabCache.NameOf(guid);
                Vector2 size = Gui.MeasureText(name);
                Rect hit = Rect.FromXYWH(x, y, size.x + 4.0f, Height);
                Result result = Gui.HitArea("##chain" + i, hit);
                Gui.Tooltip(i == chain.Count - 1 ? $"The instance's prefab{(chain.Count > 1 ? " (a variant)" : string.Empty)}; click to select it" : "A base of the prefab; click to select it");
                Color32 color = i == chain.Count - 1 ? Style.Color(StyleColor.TextSelected) : Style.Color(StyleColor.TextDim);
                if (result.Hovered())
                    draw.Line(new Vector2(x + 2.0f, y + Height - 3.0f), new Vector2(x + 2.0f + size.x, y + Height - 3.0f), color);
                draw.Text(new Vector2(x + 2.0f, MathF.Round(y + (Height - size.y) * 0.5f)), color, name);
                if (result.Clicked() && PrefabCache.PathOf(guid) is string assetPath)
                    Selection.Set(new AssetRef(assetPath));
                x += size.x + 6.0f;
                if (i < chain.Count - 1)
                {
                    float cy = y + Height * 0.5f;
                    draw.TriangleFilled(new Vector2(x, cy - 3.5f), new Vector2(x + 4.0f, cy), new Vector2(x, cy + 3.5f), Style.Color(StyleColor.TextDim));
                    x += 10.0f;
                }
            }
            if (!root && resolved is not null)
            {
                string label = resolved.Layer == PrefabLayer.Instance && resolved.Prefab.Length == 0 ? "Added here"
                    : resolved.Layer == PrefabLayer.Nested ? $"Nested · {PrefabCache.NameOf(resolved.Prefab)}"
                    : resolved.Layer == PrefabLayer.Variant ? "From the variant" : "Member";
                Color32 color = resolved.Layer == PrefabLayer.Instance && resolved.Prefab.Length == 0 ? PrefabStyle.Added : PrefabStyle.Of(resolved.Layer);
                x += PrefabStyle.Chip(draw, new Vector2(x, y + 2.0f), Height - 4.0f, label, color) + 6.0f;
            }
            if (instance.IsBroken)
            {
                x += PrefabStyle.Chip(draw, new Vector2(x, y + 2.0f), Height - 4.0f, "Broken", PrefabStyle.Broken, true) + 6.0f;
                Gui.HitArea("##broken", Rect.FromXYWH(x - 60.0f, y, 54.0f, Height));
                Gui.Tooltip(string.Join("\n", instance.Current.Errors));
            }

            float right = width - 4.0f;
            if (twoRows)
                y += Height + 2.0f;
            Rect more = Rect.FromXYWH(right - Height, y, Height, Height);
            Result moreHit = Gui.HitArea("##prefab_more", more);
            Gui.Tooltip("Prefab actions");
            if (moreHit.Hovered())
                draw.RectFilled(more, Style.Color(StyleColor.ButtonHover), 3.0f);
            draw.Icon(Icon.Kebab, more.Center, 13.0f, Style.Color(StyleColor.Text));
            if (moreHit.Clicked())
            {
                _menuAt = new Vector2(more.min.x - 160.0f, more.max.y + 2.0f);
                Gui.OpenPopup(MenuId);
            }
            right -= Height + 4.0f;

            Rect lens = Rect.FromXYWH(right - Height, y, Height, Height);
            Result lensHit = Gui.HitArea("##prefab_lens", lens);
            Gui.Tooltip(PrefabOverlay.Lens ? "Showing only what this instance changes (click to show everything)" : "Show only what this instance changes");
            if (PrefabOverlay.Lens || lensHit.Hovered())
                draw.RectFilled(lens, PrefabOverlay.Lens ? PrefabStyle.Fade(PrefabStyle.Instance, 70) : Style.Color(StyleColor.ButtonHover), 3.0f);
            draw.Icon(Icon.Filter, lens.Center, 13.0f, PrefabOverlay.Lens ? PrefabStyle.Instance : Style.Color(StyleColor.Text));
            if (lensHit.Clicked())
                PrefabOverlay.Lens = !PrefabOverlay.Lens;
            right -= Height + 4.0f;

            Rect chipRect = Rect.FromXYWH(right - chipWidth, y + 1.0f, chipWidth, Height - 2.0f);
            Result chipHit = Gui.HitArea("##prefab_chip", chipRect);
            Gui.Tooltip(overrides == 0 ? "The instance matches its prefab" : "What this instance changes; click for the list");
            Color32 chipColor = overrides > 0 ? PrefabStyle.Instance : Style.Color(StyleColor.TextDim);
            draw.RectFilled(chipRect, PrefabStyle.Fade(chipColor, chipHit.Hovered() ? (byte)70 : (byte)34), chipRect.Height * 0.5f);
            draw.Rect(chipRect, PrefabStyle.Fade(chipColor, 150), chipRect.Height * 0.5f);
            draw.CircleFilled(new Vector2(chipRect.min.x + 8.0f, chipRect.Center.y), 3.0f, chipColor);
            draw.Text(new Vector2(chipRect.min.x + 15.0f, MathF.Round(chipRect.Center.y - Gui.MeasureText(chip).y * 0.5f)), chipColor, chip);
            if (chipHit.Clicked())
            {
                _flyoutAt = new Vector2(MathF.Max(chipRect.max.x - 360.0f, 0.0f), chipRect.max.y + 4.0f);
                Gui.OpenPopup(OverridesId);
            }
            UpdateHook(chipRect);
            DrawFlyout(instance);
            DrawMenu(instance);
        }

        private static void UpdateHook(Rect chip)
        {
            string? hook = Environment.GetEnvironmentVariable("XG_UI_TEST_PREFAB_BAR");
            if (hook is null || _hookFrames < 0 || ++_hookFrames != 90)
                return;
            _hookFrames = -1;
            if (hook.Contains("lens"))
                PrefabOverlay.Lens = true;
            if (hook.Contains("overrides"))
            {
                _flyoutAt = new Vector2(MathF.Max(chip.max.x - 360.0f, 0.0f), chip.max.y + 4.0f);
                Gui.OpenPopup(OverridesId);
            }
            else if (hook.Contains("menu"))
            {
                _menuAt = new Vector2(chip.max.x - 120.0f, chip.max.y + 4.0f);
                Gui.OpenPopup(MenuId);
            }
            Debug.Log($"[Prefabs] Bar hook {hook}");
        }

        private static string ActorName(PrefabInstance instance, string path) =>
            instance.ActorAt(path) is var actor && actor.Value != 0 ? ActorTree.GetName(actor) : instance.Current.Find(path)?.Name ?? path;

        private static void DrawFlyout(PrefabInstance instance)
        {
            using var popup = Gui.Popup(OverridesId, _flyoutAt, new Vector2(360.0f, 0.0f), 6.0f);
            if (!popup.IsOpen)
                return;
            List<PrefabOverride> overrides = instance.Overrides.ToList();
            using (Gui.Horizontal())
            {
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label($"Overrides of {ActorTree.GetName(instance.Root)}");
                Gui.FlexibleSpace();
                Gui.Label(overrides.Count.ToString());
            }
            if (overrides.Count == 0)
                Gui.Label("Nothing: the instance matches its prefab.");
            float height = MathF.Min(overrides.Count * 24.0f + 4.0f, 260.0f);
            if (overrides.Count > 0)
            {
                using var scroll = Gui.ScrollArea("##prefab_override_list", new Vector2(0.0f, height));
                if (scroll.IsOpen)
                {
                    string target = instance.Guid;
                    for (int i = 0; i < overrides.Count; i++)
                    {
                        PrefabOverride entry = overrides[i];
                        string text = PrefabApply.Describe(entry, p => ActorName(instance, p));
                        using (Gui.Id(i))
                        using (Gui.Horizontal(4.0f))
                        {
                            Color32 color = entry.Op switch
                            {
                                PrefabOps.AddActor or PrefabOps.AddInstance or PrefabOps.Add => PrefabStyle.Added,
                                PrefabOps.RemoveActor or PrefabOps.Remove => PrefabStyle.Removed,
                                _ => PrefabStyle.Instance,
                            };
                            using (var mark = Gui.Canvas("##mark", new Vector2(8.0f, 20.0f)))
                                mark.Draw.CircleFilled(new Vector2(4.0f, 10.0f), 3.0f, color);
                            Gui.Label(text);
                            if (entry.Op == PrefabOps.Set)
                                Gui.Tooltip(PrefabOverlay.ChainText(instance.Current, entry.Target, entry.Component, entry.Field));
                            Gui.FlexibleSpace();
                            string? why = PrefabInstances.ApplyBlockedReason(instance, entry, target);
                            using (Gui.Disabled(why is not null))
                            {
                                if (Gui.Button("Apply"))
                                    PrefabInstances.Apply(instance, new[] { entry }, target);
                            }
                            Gui.Tooltip(why ?? $"Write it into {PrefabCache.NameOf(target)}");
                            if (Gui.Button("Revert"))
                                PrefabInstances.Revert(instance, entry);
                        }
                    }
                }
            }
            if (instance.Current.Orphaned.Count > 0 || instance.Current.Refused.Count > 0)
            {
                Gui.Space(4.0f);
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label($"Not applied ({instance.Current.Orphaned.Count + instance.Current.Refused.Count})");
                foreach (PrefabAppliedOverride lost in instance.Current.Orphaned.Concat(instance.Current.Refused).Take(8))
                    Gui.Label($"{PrefabApply.Describe(lost.Override, p => p)}: {lost.Reason.TrimStart('!')}");
            }
            Gui.Space(4.0f);
            using (Gui.Horizontal())
            {
                Gui.FlexibleSpace();
                using (Gui.Disabled(overrides.Count == 0))
                {
                    if (Gui.Button("Revert All"))
                    {
                        PrefabInstances.RevertAll(instance);
                        Gui.ClosePopup();
                    }
                    if (Gui.Button($"Apply All to {PrefabCache.NameOf(instance.Guid)}"))
                    {
                        PrefabInstances.Apply(instance, overrides, instance.Guid);
                        Gui.ClosePopup();
                    }
                }
            }
        }

        private static void DrawMenu(PrefabInstance instance)
        {
            using var popup = Gui.Popup(MenuId, _menuAt, new Vector2(190.0f, 0.0f), 4.0f);
            if (!popup.IsOpen)
                return;
            string? path = PrefabCache.PathOf(instance.Guid);
            if (Gui.Button("Open Prefab") && path is not null)
            {
                PrefabEditorPanel.Open(path);
                Gui.ClosePopup();
            }
            if (Gui.Button("Select Asset") && path is not null)
            {
                Selection.Set(new AssetRef(path));
                Gui.ClosePopup();
            }
            if (Gui.Button("Select Instance Root"))
            {
                Selection.Set(instance.Root);
                Gui.ClosePopup();
            }
            using (Gui.Disabled(PlayMode.IsActive))
            {
                if (Gui.Button("Save as Variant..."))
                {
                    Gui.ClosePopup();
                    PrefabCreate.SaveAsVariant(instance);
                }
                if (Gui.Button("Revert All"))
                {
                    PrefabInstances.RevertAll(instance);
                    Gui.ClosePopup();
                }
                if (Gui.Button("Unpack"))
                {
                    PrefabInstances.Unpack(instance);
                    Gui.ClosePopup();
                }
            }
        }
    }
}
