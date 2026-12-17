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

        // An asset reference's display name ("None" when empty).
        public static string AssetText(ResourceGUID guid)
        {
            if (guid.IsZero)
                return "None";
            string text = guid.ToString();
            string? path = PrefabCache.PathOf(text) ?? EngineAssets.PathOf(text);
            return path is not null ? AssetNames.DisplayName(path, false) : text[..Math.Min(6, text.Length)];
        }

        public static string ValueText(JsonNode? value)
        {
            if (value is null)
                return "(none)";
            if (value is JsonArray array && array.All(v => v is JsonValue))
                return string.Join(", ", array.Select(v => ValueText(v)));
            if (value is JsonObject json && json["value"] is JsonNode inner && json.Count <= 2)
                return ValueText(inner);
            if (value is JsonObject reference && reference["Guid"] is JsonObject guid && guid["Hi"] is JsonValue hi && guid["Lo"] is JsonValue lo
                && hi.TryGetValue(out ulong high) && lo.TryGetValue(out ulong low))
                return AssetText(new ResourceGUID(high, low));
            if (value is JsonValue scalar && scalar.TryGetValue(out double number))
                return number.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
            string text = value is JsonValue plain && plain.TryGetValue(out string? s) ? s : value.ToJsonString();
            return text.Length > 40 ? text[..40] + "..." : text;
        }
    }

    // The Inspector's prefab marks on field rows: a 2 px strip in the colour of the layer that set the value, a faint
    // tint and a ◆ before the label on values this instance overrides (click reverts, hover shows the chain of values,
    // right-click opens the standard field menu: Revert, Apply to each prefab of the chain), and the "Overrides only" lens.
    public sealed class PrefabOverlay : IPropertyRowDecorator
    {
        // The width of the mark column before an instance row's label.
        public const float MarkWidth = 16.0f;

        private static readonly PrefabOverlay _decorator = new();
        private static readonly ContextMenuHost _menu = new("##prefab_menu");

        private static PrefabInstance? _instance;
        private static string _path = string.Empty;
        private static string _component = string.Empty;
        private static string _prefix = string.Empty;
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

        // Marks rows of another actor of the instance (the Parameters card); BeginActor resets it.
        public static void BeginTarget(string path, string component)
        {
            _path = path;
            _component = component;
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

        public float LabelIndent(SerializedProperty property) => _instance is not null ? MarkWidth : 0.0f;

        public float FieldIndent(string field) => _instance is not null ? MarkWidth : 0.0f;

        public bool DecorateField(string field, Rect row, bool rightClicked) => Row(row, _component, _prefix + field, rightClicked);

        public bool Decorate(SerializedProperty property, Rect row, bool rightClicked)
        {
            string path = property.PropertyPath;
            int cut = path.IndexOfAny(new[] { '.', '[' });
            string field = _prefix + (cut > 0 ? path[..cut] : path);
            return Row(row, _component, field, rightClicked);
        }

        // Marks one row (the Transform card calls it with component "transform" and position/rotation/scale). The marks
        // sit in a column before the label (LabelIndent): the layer strip, then ◆ on this instance's overrides (click
        // reverts, right-click opens the field menu), else a lock or a parameter star.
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
            bool marked = layer is PrefabLayer l && l != PrefabLayer.Base;
            Painter draw = Gui.Draw;
            if (marked)
            {
                Color32 color = PrefabStyle.Of(layer!.Value);
                draw.RectFilled(Rect.FromXYWH(row.min.x, row.min.y + 1.0f, 2.0f, row.Height - 2.0f), color);
                if (own)
                    draw.RectFilled(Rect.FromXYWH(row.min.x + row.Width * 0.42f, row.min.y, row.Width * 0.58f, row.Height), PrefabStyle.Fade(color, 22), 3.0f);
            }
            Vector2 c = new(row.min.x + 9.0f, row.min.y + MathF.Min(row.Height, 22.0f) * 0.5f);
            if (!own && !locked && !parameter && !marked)
                return false;
            Result hit;
            using (Gui.Id(component + "|" + field))
                hit = Gui.HitArea("##prefab_mark", Rect.FromXYWH(row.min.x - 1.0f, row.min.y, MarkWidth, MathF.Min(row.Height, 22.0f)));
            if (own)
            {
                float r = hit.Hovered() ? 5.0f : 4.0f;
                Color32 color = PrefabStyle.Instance;
                draw.TriangleFilled(new Vector2(c.x, c.y - r), new Vector2(c.x + r, c.y), new Vector2(c.x - r, c.y), color);
                draw.TriangleFilled(new Vector2(c.x - r, c.y), new Vector2(c.x + r, c.y), new Vector2(c.x, c.y + r), color);
            }
            else if (locked)
                draw.Icon(Icon.Lock, c, 10.0f, Style.Color(StyleColor.TextDim));
            else if (parameter)
                draw.Icon(Icon.Star, c, 9.0f, PrefabStyle.Prefab);
            string tip = ChainText(resolved, _path, component, field);
            if (locked)
                tip += "\nLocked by the prefab: instances can't change it";
            else if (parameter)
                tip += "\nA parameter of the prefab";
            Gui.Tooltip(own ? tip + "\nClick to revert; right-click for more" : tip);
            if (own && hit.Clicked())
            {
                PrefabInstances.Revert(instance, match);
                return true;
            }
            if ((rightClicked || (hit & Result.RightClicked) != 0) && own)
            {
                _menu.Open(new ContextMenuContext(PrefabMenus.FieldSource, new object[] { new PrefabFieldTarget(instance, _path, component, field) }, null));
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

        // Opens the prefab bar's menu for an actor.
        public static void OpenBarMenu(ActorID actor, Vector2? at = null)
        {
            ContextMenuContext context = new(PrefabMenus.BarSource, new object[] { actor }, null);
            if (at is Vector2 position)
                _menu.Open(context, position);
            else
                _menu.Open(context);
        }

        // Opens a prefab menu (Apply, Remap) at the mouse, or at a spot in the content's draw space.
        public static void OpenMenu(ContextMenuContext context, Vector2? at = null)
        {
            if (at is Vector2 position)
                _menu.Open(context, position);
            else
                _menu.Open(context);
        }

        // The field and bar menus; drawn by the Inspector after the cards, in the content's draw space.
        public static void OnGUI() => _menu.OnGUI();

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
            _menu.Open(new ContextMenuContext(PrefabMenus.FieldSource, new object[] { new PrefabFieldTarget(instance, _path, entry.Component, entry.Field) }, null), at.min);
            Debug.Log($"[Prefabs] Field menu {entry.Field}: {ChainText(instance.Current, _path, entry.Component, entry.Field)}");
        }
    }

    // The prefab bar under an instance actor's name in the Inspector: the prefab chain (click selects the asset), the
    // member's layer, the overrides chip (opens a flyout listing every change with Apply/Revert), the lens and a menu.
    public static class PrefabBar
    {
        private const float Height = 20.0f;

        private static Vector2 _barAt;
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
                + (root ? 0.0f : 110.0f + Gui.MeasureText("in " + ActorTree.GetName(instance.Root)).x) + chipWidth + Height * 2.0f + 20.0f;
            bool twoRows = needed > width;
            float barHeight = twoRows ? Height * 2.0f + 8.0f : Height + 6.0f;
            _barAt = Gui.CursorPosition;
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
                Gui.Tooltip((i == chain.Count - 1 ? $"The instance's prefab{(chain.Count > 1 ? " (a variant)" : string.Empty)}" : "A base of the prefab")
                    + "; click to open it in the Prefab Editor, Alt+click to show it in the Navigator");
                Color32 color = i == chain.Count - 1 ? Style.Color(StyleColor.TextSelected) : Style.Color(StyleColor.TextDim);
                if (result.Hovered())
                    draw.Line(new Vector2(x + 2.0f, y + Height - 3.0f), new Vector2(x + 2.0f + size.x, y + Height - 3.0f), color);
                draw.Text(new Vector2(x + 2.0f, MathF.Round(y + (Height - size.y) * 0.5f)), color, name);
                if (result.Clicked())
                    PrefabMenus.OpenOrPing(guid);
                x += size.x + 6.0f;
                if (i < chain.Count - 1)
                {
                    float cy = y + Height * 0.5f;
                    draw.TriangleFilled(new Vector2(x, cy - 3.5f), new Vector2(x + 4.0f, cy), new Vector2(x, cy + 3.5f), Style.Color(StyleColor.TextDim));
                    x += 10.0f;
                }
            }
            if (!root)
            {
                string rootName = "in " + ActorTree.GetName(instance.Root);
                Vector2 size = Gui.MeasureText(rootName);
                Result rootHit = Gui.HitArea("##instance_root", Rect.FromXYWH(x, y, size.x + 4.0f, Height));
                Gui.Tooltip("This actor is part of the instance; click to select its root");
                Color32 rootColor = rootHit.Hovered() ? Style.Color(StyleColor.Text) : Style.Color(StyleColor.TextDim);
                draw.Text(new Vector2(x + 2.0f, MathF.Round(y + (Height - size.y) * 0.5f)), rootColor, rootName);
                if (rootHit.Clicked())
                    Selection.Set(instance.Root);
                x += size.x + 10.0f;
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
                PrefabOverlay.OpenBarMenu(actor, _barAt + new Vector2(MathF.Max(more.max.x - ContextMenu.ListWidth, 0.0f), more.max.y + 2.0f));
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
            Gui.Tooltip(overrides == 0 ? "The instance matches its prefab" : "What this instance changes; click for the Overrides tab");
            Color32 chipColor = overrides > 0 ? PrefabStyle.Instance : Style.Color(StyleColor.TextDim);
            draw.RectFilled(chipRect, PrefabStyle.Fade(chipColor, chipHit.Hovered() ? (byte)70 : (byte)34), chipRect.Height * 0.5f);
            draw.Rect(chipRect, PrefabStyle.Fade(chipColor, 150), chipRect.Height * 0.5f);
            draw.CircleFilled(new Vector2(chipRect.min.x + 8.0f, chipRect.Center.y), 3.0f, chipColor);
            draw.Text(new Vector2(chipRect.min.x + 15.0f, MathF.Round(chipRect.Center.y - Gui.MeasureText(chip).y * 0.5f)), chipColor, chip);
            if (chipHit.Clicked())
                OverridesRequested = true;
            UpdateHook(actor, chipRect);
        }

        // Set when the override chip was clicked; the Inspector switches to its Overrides tab and clears it.
        public static bool OverridesRequested { get; set; }

        private static void UpdateHook(ActorID actor, Rect chip)
        {
            string? hook = Environment.GetEnvironmentVariable("XG_UI_TEST_PREFAB_BAR");
            if (hook is null || _hookFrames < 0 || ++_hookFrames != 90)
                return;
            _hookFrames = -1;
            if (hook.Contains("lens"))
                PrefabOverlay.Lens = true;
            if (hook.Contains("overrides"))
                OverridesRequested = true;
            else if (hook.Contains("menu"))
                PrefabOverlay.OpenBarMenu(actor, _barAt + new Vector2(MathF.Max(chip.max.x - 120.0f, 0.0f), chip.max.y + 4.0f));
            Debug.Log($"[Prefabs] Bar hook {hook}");
        }
    }

    // Instance extras in the Inspector's card list: header chips ("N overrides", "Added"), the Parameters card first on
    // an instance root, and removed components as struck-through ghost cards with Restore.
    public static class PrefabCards
    {
        private static readonly Dictionary<object, SerializedObject> _serialized = new(ReferenceEqualityComparer.Instance);
        private static int _version = -1;

        // Chips for the next card's header.
        public static void Badges(ActorID actor, object component)
        {
            if (PrefabOverlay.Instance is not { } instance)
                return;
            string path = PrefabOverlay.Path;
            string id = component is Transform ? PrefabResolved.TransformComponent : PrefabInstances.ComponentId(actor, component) ?? string.Empty;
            if (id.Length == 0)
                return;
            List<PrefabOverride> own = instance.OverridesOf(path).ToList();
            if (own.Any(o => o.Op == PrefabOps.Add && string.Equals(o.NewComponent?.Id, id, StringComparison.OrdinalIgnoreCase)))
                Gui.CardBadge("Added", PrefabStyle.Added, "This instance added the component; Apply writes it into the prefab");
            int count = own.Count(o => o.Op == PrefabOps.Set && string.Equals(o.Component, id, StringComparison.OrdinalIgnoreCase));
            if (count > 0)
                Gui.CardBadge(count == 1 ? "1 override" : $"{count} overrides", PrefabStyle.Instance, "Values this instance changes in the component");
        }

        // The Parameters card: every field the prefab exposes, from any actor of the instance (instance roots only).
        public static void DrawParameters(ActorID actor, bool readOnly)
        {
            if (PrefabOverlay.Instance is not { } instance || instance.Root.Value != actor.Value || instance.Current.Parameters.Count == 0)
                return;
            if (_version != instance.Version)
            {
                _serialized.Clear();
                _version = instance.Version;
            }
            List<PrefabFieldRef> parameters = instance.Current.Parameters;
            Gui.CardBadge(parameters.Count.ToString(), PrefabStyle.Prefab, "Fields the prefab exposes for its instances");
            using (Gui.Id("prefab_parameters"))
            using (var card = Gui.Card("##parameters", "Parameters", Icon.Star, default, PrefabStyle.Prefab))
            {
                if (card.IsOpen)
                {
                    using var disabled = Gui.Disabled(readOnly);
                    List<object> components = new();
                    List<PrefabResolvedActor> actors = instance.Current.Actors;
                    List<PrefabFieldRef> sorted = parameters.OrderBy(p => actors.FindIndex(a => string.Equals(a.Path, p.Target, StringComparison.OrdinalIgnoreCase))).ToList();
                    string? group = null;
                    for (int i = 0; i < sorted.Count; i++)
                    {
                        PrefabFieldRef parameter = sorted[i];
                        if (!string.Equals(group, parameter.Target, StringComparison.OrdinalIgnoreCase))
                        {
                            group = parameter.Target;
                            using (Gui.Id("group" + i))
                                DrawActorLine(instance, parameter.Target);
                        }
                        using (Gui.Id(i))
                            DrawParameter(instance, parameter, components);
                    }
                }
            }
            PrefabOverlay.BeginActor(actor);
            Gui.Space(2.0f);
        }

        private static void DrawActorLine(PrefabInstance instance, string path)
        {
            ActorID owner = instance.ActorAt(path);
            string name = owner.Value != 0 ? ActorTree.GetName(owner) : instance.Current.Find(path)?.Name ?? path;
            using var canvas = Gui.Canvas("##actor", new Vector2(MathF.Max(Gui.AvailableSize.x, 20.0f), 18.0f));
            Color32 dim = Style.Color(StyleColor.TextDim);
            canvas.Draw.Icon(Icon.Actor, new Vector2(7.0f, 9.0f), 11.0f, dim);
            canvas.Draw.Text(new Vector2(17.0f, MathF.Round(9.0f - Gui.MeasureText(name).y * 0.5f)), dim, name);
        }

        private static void DrawParameter(PrefabInstance instance, PrefabFieldRef parameter, List<object> components)
        {
            ActorID owner = instance.ActorAt(parameter.Target);
            string label = SerializedProperty.Nicify(parameter.Field);
            string where = owner.Value != 0 && owner.Value != instance.Root.Value ? ActorTree.GetName(owner) : string.Empty;
            object? live = null;
            if (owner.Value != 0 && parameter.Component != PrefabResolved.TransformComponent && !parameter.Field.StartsWith("data[", StringComparison.Ordinal))
            {
                components.Clear();
                ActorTree.GetComponents(owner, components);
                live = components.FirstOrDefault(c => string.Equals(PrefabInstances.ComponentId(owner, c), parameter.Component, StringComparison.OrdinalIgnoreCase));
            }
            SerializedProperty? property = null;
            if (live is not null)
            {
                if (!_serialized.TryGetValue(live, out SerializedObject? serialized))
                    _serialized[live] = serialized = new SerializedObject(live);
                property = serialized.Properties.FirstOrDefault(p => p.Name == parameter.Field);
            }
            if (property is null)
            {
                JsonNode? value = instance.Current.Chain(parameter.Target, parameter.Component, parameter.Field).LastOrDefault()?.Value;
                Gui.PropertyLabel(label, PrefabStyle.ValueText(value));
                Gui.Tooltip(where.Length > 0 ? $"On {where}; edit it on that actor" : "Edit it in its component");
                return;
            }
            PrefabOverlay.BeginTarget(parameter.Target, parameter.Component);
            EditorGUI.PropertyField(property, label);
            if (where.Length > 0)
                Gui.Tooltip($"On {where}");
        }

        // Ghost cards for the components the prefab has on this actor but the instance (or a variant) removed.
        public static void DrawRemoved(ActorID actor, bool readOnly)
        {
            if (PrefabOverlay.Instance is not { } instance || instance.Current.Find(PrefabOverlay.Path) is not { } resolved)
                return;
            string path = PrefabOverlay.Path;
            for (int i = 0; i < resolved.RemovedComponents.Count; i++)
            {
                SceneComponentAsset removed = resolved.RemovedComponents[i];
                PrefabOverride? entry = instance.OverridesOf(path).FirstOrDefault(o => o.Op == PrefabOps.Remove
                    && string.Equals(o.Component, removed.Id, StringComparison.OrdinalIgnoreCase));
                using (Gui.Id("removed" + i))
                    DrawGhost(instance, removed, entry, readOnly);
                Gui.Space(2.0f);
            }
        }

        private static string TypeName(string key)
        {
            string full = key.Split(',')[0].Trim();
            int dot = full.LastIndexOf('.');
            return SerializedProperty.Nicify(dot >= 0 ? full[(dot + 1)..] : full);
        }

        private static void DrawGhost(PrefabInstance instance, SceneComponentAsset removed, PrefabOverride? entry, bool readOnly)
        {
            const float height = 24.0f;
            float width = MathF.Max(Gui.AvailableSize.x, 60.0f);
            using var canvas = Gui.Canvas("##ghost", new Vector2(width, height));
            Painter draw = canvas.Draw;
            Rect rect = Rect.FromXYWH(0.0f, 0.0f, width, height);
            draw.RectFilled(rect, PrefabStyle.Fade(PrefabStyle.Removed, 18), 4.0f);
            draw.Rect(rect, PrefabStyle.Fade(PrefabStyle.Removed, 90), 4.0f);
            Color32 dim = Style.Color(StyleColor.TextDim);
            draw.Icon(Icon.Script, new Vector2(16.0f, height * 0.5f), 13.0f, dim);
            string name = TypeName(removed.Type);
            Vector2 size;
            using (Gui.Font(FontStyle.Bold))
            {
                size = Gui.MeasureText(name);
                draw.Text(new Vector2(28.0f, MathF.Round((height - size.y) * 0.5f)), dim, name);
            }
            draw.Line(new Vector2(27.0f, height * 0.5f), new Vector2(29.0f + size.x, height * 0.5f), dim);
            float x = 36.0f + size.x;
            bool canRestore = entry is not null && !readOnly && !PlayMode.IsActive;
            string restore = "Restore";
            float buttonWidth = Gui.MeasureText(restore).x + 16.0f;
            Rect button = Rect.FromXYWH(width - buttonWidth - 3.0f, 3.0f, buttonWidth, height - 6.0f);
            Result hit = Gui.HitArea("##restore", button);
            Gui.Tooltip(entry is null ? "Removed by a prefab of the chain; restore it there"
                : canRestore ? "Bring the component back from the prefab" : "Not while the actor is read-only or during play");
            if (button.min.x > x + Gui.MeasureText("Removed").x + 18.0f)
                PrefabStyle.Chip(draw, new Vector2(x, 4.0f), height - 8.0f, "Removed", PrefabStyle.Removed);
            {
                draw.RectFilled(button, canRestore && hit.Hovered() ? Style.Color(StyleColor.ButtonHover) : Style.Color(StyleColor.Button), 2.0f);
                Vector2 text = Gui.MeasureText(restore);
                draw.Text(new Vector2(button.min.x + 8.0f, MathF.Round(button.Center.y - text.y * 0.5f)), canRestore ? Style.Color(StyleColor.Text) : dim, restore);
            }
            if (canRestore && hit.Clicked())
                PrefabInstances.Revert(instance, entry!);
        }
    }
}
