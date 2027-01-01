// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The traits and the layer in the Inspector's actor header. The layer is a capsule on the ID line. Under it the traits are
    // a centred row of icons that opens into capsules: clicking one offers the trait to the children without it, its x takes
    // it off, + lists them all. Adding, removing and changing the layer ask about the children when that would change any.
    internal sealed class NodeHeader
    {
        private const int Navmesh = 4;
        // Shown, never changed here: the editor keeps it.
        internal const int Prefab = 5;
        private const float CapsuleHeight = 18.0f;
        private const float CapsuleGap = 4.0f;
        private const float CapsulePad = 8.0f;
        private const float CloseWidth = 17.0f;
        private const float FontSize = 11.0f;
        private const float IconSize = 12.0f;
        private const float IconStep = 17.0f;
        private const float FoldedHeight = 16.0f;
        private const float StripHeight = 10.0f;
        private const float LayerMaxWidth = 112.0f;
        private const float LayerMinWidth = 54.0f;
        private const float MenuWidth = 220.0f;
        private const float MenuMaxHeight = 300.0f;
        private const float SlideSeconds = 0.16f;
        private const string LayerMenuId = "##layer_menu";
        private const string TraitMenuId = "##trait_menu";

        private static readonly Color32 _greyText = new(160, 160, 160, 255);
        private static readonly Color32 _greyBorder = new(74, 74, 74, 255);
        private static readonly Color32 _greyFill = new(42, 42, 42, 255);
        private static readonly Color32 _greyHover = new(53, 53, 53, 255);
        private static readonly Color32 _offIcon = new(138, 138, 138, 255);
        private static readonly Color32 _borderBase = new(26, 26, 26, 255);
        private static readonly Color32 _fillBase = new(28, 28, 28, 255);
        private static readonly Color32 _iconHover = new(74, 74, 74, 255);
        private static readonly Color32 _stripHover = new(63, 63, 63, 255);

        internal readonly record struct Capsule(int Trait, NodeLabelLook Look, string Text, bool IsOn, bool HasClose)
        {
            public Rect Rect { get; init; }
        }

        private float _progress = -1.0f;
        private bool _openLayerMenu;
        private bool _openTraitMenu;
        private Vector2 _layerMenuAt;
        private Vector2 _traitMenuAt;

        // Test hook (XG_UI_TEST_UNDO step header:<command>): taken by the next header that is drawn.
        internal static string? Hook { get; set; }

        public bool IsOpen { get; set; }

        // Where the header ended on the last frame, in the content's space.
        public float Bottom { get; private set; }

        public static bool CanEdit(ActorID actor) => EditorIcons.CanEdit(actor);

        // ------------------------------------------------------------
        // Layer
        // ------------------------------------------------------------
        // Draws the layer's capsule with its right end at right and returns its left end. It is at most maxWidth wide.
        public float DrawLayerCapsule(ActorID actor, float right, float top, float maxWidth, bool readOnly)
        {
            int layer = (int)ActorTree.GetLayer(actor);
            string name = LayerProjectSettings.Active.Name(layer);
            NodeLabelLook look = NodeLabelLook.OfLayer(layer);
            bool plain = layer == 0 && !look.IsTinted;
            Color32 color = NodeLabelLook.Lighten(look.Color);
            const float around = 7.0f + IconSize + 4.0f + 4.0f + 7.0f + 7.0f;
            maxWidth = MathF.Max(MathF.Min(maxWidth, LayerMaxWidth), LayerMinWidth);
            Painter draw = Gui.Draw;
            using (Gui.Font(FontStyle.Default, FontSize))
            {
                string text = ComponentsInspectorTool.FitText(name, maxWidth - around);
                Vector2 size = Gui.MeasureText(text);
                float width = MathF.Ceiling(size.x + around);
                Rect rect = Rect.FromXYWH(right - width, top, width, CapsuleHeight);
                Result hit = Gui.HitArea("##layer_capsule", rect);
                bool hovered = !readOnly && hit.Hovered();
                Color32 tone = plain ? _greyText : color;
                draw.RectFilled(rect, plain ? hovered ? _greyHover : _greyFill : NodeLabelLook.Mix(color, _fillBase, hovered ? 0.26f : 0.16f), CapsuleHeight * 0.5f);
                draw.Rect(rect, plain ? _greyBorder : NodeLabelLook.Mix(color, _borderBase, 0.5f), CapsuleHeight * 0.5f);
                float middle = rect.min.y + CapsuleHeight * 0.5f;
                look.Draw(draw, new Vector2(rect.min.x + 7.0f + IconSize * 0.5f, middle), look.Icon?.Texture is null ? IconSize : IconSize + 1.0f, tone);
                draw.Text(new Vector2(rect.min.x + 7.0f + IconSize + 4.0f, MathF.Round(middle - size.y * 0.5f)), tone, text);
                float arrow = rect.max.x - 7.0f - 3.5f;
                if (!readOnly)
                    draw.TriangleFilled(new Vector2(arrow - 3.5f, middle - 2.0f), new Vector2(arrow + 3.5f, middle - 2.0f), new Vector2(arrow, middle + 2.0f), tone);
                if (!readOnly && hit.Clicked() || Take("layermenu"))
                {
                    _layerMenuAt = new Vector2(MathF.Max(rect.max.x - MenuWidth, 0.0f), rect.max.y + 2.0f);
                    _openLayerMenu = true;
                }
                Gui.Tooltip($"Layer: {name}" + (readOnly ? " (can't be changed here)" : string.Empty));
                return rect.min.x;
            }
        }

        private void DrawLayerMenu(ActorID actor)
        {
            if (_openLayerMenu)
            {
                _openLayerMenu = false;
                Gui.OpenPopup(LayerMenuId);
            }
            LayerProjectSettings settings = LayerProjectSettings.Active;
            int current = (int)ActorTree.GetLayer(actor);
            int picked = -1;
            using (var popup = Gui.Popup(LayerMenuId, _layerMenuAt, new Vector2(MenuWidth, 0.0f), 4.0f))
            {
                if (!popup.IsOpen)
                    return;
                List<int> layers = Enumerable.Range(0, NodeLabelSettings.Count).Where(i => settings.IsListed(i) || i == current).ToList();
                Heading("Layer");
                DrawRows("##layers", layers.Count, (draw, row, rect) =>
                {
                    int layer = layers[row];
                    if (NodeLabelRow.Draw(draw, "##layer" + layer, rect, NodeLabelLook.OfLayer(layer), $"{layer}: {settings.Name(layer)}",
                            layer == current ? "The actor's layer. Click to set it on the children" : "Put the actor on this layer", layer == current, ToggleDot.Radio))
                        picked = layer;
                });
                if (EditButton("Edit Layers...", "Names, icons and colours of the layers"))
                {
                    Gui.ClosePopup();
                    ProjectSettingsDialog.Open(LayerProjectSettings.Id);
                }
                if (picked >= 0)
                    Gui.ClosePopup();
            }
            if (picked >= 0)
                PickLayer(actor, picked);
        }

        private static void PickLayer(ActorID actor, int layer)
        {
            List<ActorID> all = Descendants(actor);
            List<ActorID> others = all.Where(a => ActorTree.GetLayer(a) != (uint)layer).ToList();
            bool same = ActorTree.GetLayer(actor) == (uint)layer;
            if (others.Count == 0)
            {
                if (!same)
                    SetLayer([actor], layer);
                return;
            }
            string name = Short(LayerProjectSettings.Active.Name(layer));
            string detail = $"{others.Count} of the {all.Count} actors under {Short(ActorTree.GetName(actor))} are on another layer.";
            Ask("Set Layer", same ? $"Set the children to the layer \"{name}\"?" : $"Set the children to the layer \"{name}\" too?", detail,
                NodeLabelLook.OfLayer(layer), same ? "Set on Children" : null, all: () => SetLayer(same ? others : [actor, .. others], layer), one: () => SetLayer([actor], layer));
        }

        private static void SetLayer(IReadOnlyList<ActorID> actors, int layer)
        {
            foreach (ActorID actor in actors)
                ActorTree.SetLayer(actor, (uint)layer);
            Debug.Log($"[Debug] Inspector set layer {layer} on {actors.Count} actor(s)");
        }

        // ------------------------------------------------------------
        // Traits
        // ------------------------------------------------------------
        internal static NodeTraits Bit(int trait) => (NodeTraits)(1u << trait);

        // Include in Navmesh is saved inverted.
        internal static bool Has(ActorID actor, int trait) => (ActorTree.GetTraits(actor) & Bit(trait)) != 0 != (trait == Navmesh);

        internal static string NameOf(int trait) => trait switch
        {
            Navmesh => "Include in Navmesh",
            Prefab => "Prefab",
            _ => TraitProjectSettings.Active.Name(trait),
        };

        internal static NodeLabelLook LookOf(int trait) => trait switch
        {
            Navmesh => NodeLabelLook.Navmesh,
            Prefab => new NodeLabelLook(new ComponentIcon(Icon.Prefab, null, PrefabStyle.Prefab), PrefabStyle.Prefab, true),
            _ => NodeLabelLook.OfTrait(trait),
        };

        internal static string DescribePrefab(ActorID actor) => PrefabInstances.OfRoot(actor) is { } instance ? $"Prefab: an instance of {instance.Name}" : "Prefab";

        // The actors under actor that can be edited.
        internal static List<ActorID> Descendants(ActorID actor)
        {
            List<ActorID> result = new();
            List<ActorID> children = new();
            ActorTree.GetChildren(actor, children);
            foreach (ActorID child in children)
            {
                if (ArchetypeDriver.IsCompositionActor(child))
                    continue;
                if (CanEdit(child))
                    result.Add(child);
                result.AddRange(Descendants(child));
            }
            return result;
        }

        private static List<Capsule> CapsulesOf(ActorID actor, bool readOnly)
        {
            bool baked = Has(actor, Navmesh);
            List<Capsule> capsules = [new(Navmesh, NodeLabelLook.Navmesh, baked ? "Navmesh" : "Not in Navmesh", baked, baked && !readOnly)];
            if (Has(actor, Prefab))
                capsules.Add(new Capsule(Prefab, LookOf(Prefab), NameOf(Prefab), true, false));
            for (int i = TraitProjectSettings.Active.First; i < NodeLabelSettings.Count; i++)
                if (Has(actor, i))
                    capsules.Add(new Capsule(i, NodeLabelLook.OfTrait(i), NameOf(i), true, !readOnly));
            return capsules;
        }

        // The row under the ID, across the header: icons, or the capsules while open, then the strip with the chevron that
        // switches between them. headerTop is where the coloured stripe at the left edge began.
        public void DrawTraits(ActorID actor, bool readOnly, float headerTop, Color32 stripe)
        {
            float width = MathF.Max(Gui.AvailableSize.x, 40.0f);
            List<Capsule> capsules = CapsulesOf(actor, readOnly);
            float openHeight = Layout(capsules, width, !readOnly, out Rect plus);
            _progress = _progress < 0.0f ? IsOpen ? 1.0f : 0.0f : UIAnimation.Step(_progress, IsOpen, SlideSeconds, PlayMode.FrameSeconds);
            float shown = MathF.Round(FoldedHeight + (openHeight - FoldedHeight) * UIAnimation.EaseOut(_progress));
            using (Gui.Canvas("##traits", new Vector2(width, shown + StripHeight))) { }
            Rect area = Gui.ItemRect;
            Painter draw = Gui.Draw;
            draw.RectFilled(Rect.FromXYWH(-6.0f, headerTop, 3.0f, area.max.y - headerTop), stripe);
            bool toggle = Take("toggle");
            Rect body = Rect.FromXYWH(area.min.x, area.min.y, width, shown);
            if (_progress <= 0.0f)
                toggle |= DrawIcons(draw, body, capsules);
            else
            {
                draw.PushClip(new Rect(body.min, new Vector2(body.max.x + 1.0f, body.max.y)));
                DrawCapsules(draw, body.min, actor, capsules, plus, readOnly);
                draw.PopClip();
            }
            Rect strip = new(new Vector2(-6.0f, body.max.y), new Vector2(width + 6.0f, body.max.y + StripHeight));
            Result hit = Gui.HitArea("##traits_strip", strip);
            Gui.Tooltip(IsOpen ? "Show the traits as icons" : "Show the traits");
            if (hit.Hovered())
                draw.RectFilled(strip, _stripHover);
            Bottom = strip.max.y;
            Color32 chevron = Style.Color(hit.Hovered() ? StyleColor.Text : StyleColor.TextDim);
            Vector2 center = new(MathF.Round(strip.Center.x), strip.Center.y);
            float tip = IsOpen ? -1.5f : 1.5f;
            draw.Polyline([center + new Vector2(-4.0f, -tip), center + new Vector2(0.0f, tip), center + new Vector2(4.0f, -tip)], chevron, false, 1.3f);
            if (toggle || hit.Clicked())
                IsOpen = !IsOpen;
            RunHook(actor, plus, body.min);
            DrawTraitMenu(actor);
            DrawLayerMenu(actor);
        }

        // Places the capsules in centred rows, + last; the height they need.
        private static float Layout(List<Capsule> capsules, float width, bool withPlus, out Rect plus)
        {
            plus = default;
            List<float> widths = new();
            using (Gui.Font(FontStyle.Default, FontSize))
                foreach (Capsule capsule in capsules)
                    widths.Add(MathF.Min(MathF.Ceiling(WidthOf(capsule)), width));
            if (withPlus)
                widths.Add(CapsuleHeight + 4.0f);
            float y = 2.0f;
            for (int first = 0; first < widths.Count;)
            {
                int end = first + 1;
                float line = widths[first];
                while (end < widths.Count && line + CapsuleGap + widths[end] <= width)
                    line += CapsuleGap + widths[end++];
                float x = MathF.Round((width - line) * 0.5f);
                for (int i = first; i < end; i++)
                {
                    Rect rect = Rect.FromXYWH(x, y, widths[i], CapsuleHeight);
                    if (i < capsules.Count)
                        capsules[i] = capsules[i] with { Rect = rect };
                    else
                        plus = rect;
                    x += widths[i] + CapsuleGap;
                }
                first = end;
                y += CapsuleHeight + CapsuleGap;
            }
            return y - CapsuleGap + 2.0f;
        }

        private static float WidthOf(in Capsule capsule) =>
            CapsulePad + (capsule.Look.Icon is null ? 0.0f : IconSize + 4.0f) + Gui.MeasureText(capsule.Text).x + (capsule.HasClose ? 2.0f + CloseWidth : CapsulePad);

        private static void DrawCapsule(Painter draw, Rect rect, in Capsule capsule, bool hovered)
        {
            Color32 tone = capsule.IsOn ? NodeLabelLook.Lighten(capsule.Look.Color) : _greyText;
            draw.RectFilled(rect, capsule.IsOn ? NodeLabelLook.Mix(tone, _fillBase, hovered ? 0.26f : 0.16f) : hovered ? _greyHover : _greyFill, CapsuleHeight * 0.5f);
            draw.Rect(rect, capsule.IsOn ? NodeLabelLook.Mix(tone, _borderBase, 0.5f) : _greyBorder, CapsuleHeight * 0.5f);
            float x = rect.min.x + CapsulePad, middle = rect.min.y + CapsuleHeight * 0.5f;
            if (capsule.Look.Icon is not null)
            {
                capsule.Look.Draw(draw, new Vector2(x + IconSize * 0.5f, middle), IconSize, tone);
                x += IconSize + 4.0f;
            }
            using (Gui.Font(FontStyle.Default, FontSize))
            {
                string text = ComponentsInspectorTool.FitText(capsule.Text, rect.max.x - x - (capsule.HasClose ? CloseWidth + 2.0f : CapsulePad) + 1.0f);
                draw.Text(new Vector2(x, MathF.Round(middle - Gui.MeasureText(text).y * 0.5f)), tone, text);
            }
        }

        private void DrawCapsules(Painter draw, Vector2 at, ActorID actor, List<Capsule> capsules, Rect plus, bool readOnly)
        {
            foreach (Capsule capsule in capsules)
            {
                Rect rect = new(at + capsule.Rect.min, at + capsule.Rect.max);
                Rect close = new(new Vector2(rect.max.x - CloseWidth, rect.min.y), rect.max);
                Rect label = capsule.HasClose ? new Rect(rect.min, new Vector2(close.min.x, rect.max.y)) : rect;
                Result hit = Gui.HitArea("##trait" + capsule.Trait, label);
                Gui.Tooltip(Describe(actor, capsule, readOnly));
                Result closeHit = Result.None;
                if (capsule.HasClose)
                {
                    closeHit = Gui.HitArea("##remove" + capsule.Trait, close);
                    Gui.Tooltip(capsule.Trait == Navmesh ? "Leave the actor out of navmesh bakes" : $"Remove {capsule.Text}");
                }
                bool hovered = hit.Hovered() || closeHit.Hovered();
                DrawCapsule(draw, rect, capsule, hovered && !readOnly && capsule.Trait != Prefab);
                if (capsule.HasClose)
                {
                    Color32 tone = NodeLabelLook.Lighten(capsule.Look.Color);
                    tone.a = (byte)(closeHit.Hovered() ? 255 : hovered ? 178 : 90);
                    Vector2 center = new(close.Center.x - 1.0f, close.Center.y);
                    draw.Line(center + new Vector2(-2.5f, -2.5f), center + new Vector2(2.5f, 2.5f), tone, 1.2f);
                    draw.Line(center + new Vector2(-2.5f, 2.5f), center + new Vector2(2.5f, -2.5f), tone, 1.2f);
                }
                if (readOnly || capsule.Trait == Prefab)
                    continue;
                if (closeHit.Clicked())
                    Change(actor, capsule.Trait, false, false);
                else if (hit.Clicked())
                    Press(actor, capsule.Trait);
            }
            if (readOnly)
                return;
            Rect add = new(at + plus.min, at + plus.max);
            Result addHit = Gui.HitArea("##add_trait", add);
            Gui.Tooltip("Add or edit traits");
            draw.RectFilled(add, addHit.Hovered() ? _greyHover : _greyFill, CapsuleHeight * 0.5f);
            draw.Rect(add, _greyBorder, CapsuleHeight * 0.5f);
            draw.Line(add.Center - new Vector2(3.5f, 0.0f), add.Center + new Vector2(3.5f, 0.0f), Style.Color(StyleColor.Text), 1.2f);
            draw.Line(add.Center - new Vector2(0.0f, 3.5f), add.Center + new Vector2(0.0f, 3.5f), Style.Color(StyleColor.Text), 1.2f);
            if (addHit.Clicked())
                OpenTraitMenu(add);
        }

        private void OpenTraitMenu(Rect from)
        {
            _traitMenuAt = new Vector2(Math.Clamp(from.Center.x - MenuWidth * 0.5f, 0.0f, MathF.Max(Gui.AvailableSize.x - MenuWidth, 0.0f)), from.max.y + 2.0f);
            _openTraitMenu = true;
        }

        // True when one was clicked. Hovering one shows its capsule.
        private static bool DrawIcons(Painter draw, Rect body, List<Capsule> capsules)
        {
            float room = body.Width - 28.0f;
            int fit = Math.Max((int)(room / IconStep), 1);
            int count = capsules.Count <= fit ? capsules.Count : Math.Max((int)((room - 20.0f) / IconStep), 1);
            string rest = count < capsules.Count ? $"+{capsules.Count - count}" : string.Empty;
            bool clicked = false;
            using (Gui.Font(FontStyle.Default, FontSize))
            {
                Vector2 restSize = Gui.MeasureText(rest.Length > 0 ? rest : "+");
                float restWidth = rest.Length > 0 ? restSize.x + 6.0f : 0.0f;
                float x = body.min.x + MathF.Round((body.Width - count * IconStep - restWidth) * 0.5f);
                for (int i = 0; i < count; i++, x += IconStep)
                {
                    Capsule capsule = capsules[i];
                    Rect cell = Rect.FromXYWH(x, body.min.y, IconStep, FoldedHeight);
                    Result hit = Gui.HitArea("##icon" + capsule.Trait, cell);
                    clicked |= hit.Clicked();
                    if (hit.Hovered())
                        draw.RectFilled(cell, _iconHover, 3.0f);
                    Color32 tone = capsule.IsOn ? NodeLabelLook.Lighten(capsule.Look.Color) : _offIcon;
                    capsule.Look.Draw(draw, cell.Center, capsule.Look.Icon?.Texture is not null ? 15.0f : capsule.Look.Icon is null ? 11.0f : 13.0f, tone);
                    if (hit.Hovered())
                        DrawTip(draw, body, cell, capsule with { HasClose = false });
                }
                if (rest.Length > 0)
                {
                    Rect cell = Rect.FromXYWH(x, body.min.y, restWidth, FoldedHeight);
                    Result hit = Gui.HitArea("##rest", cell);
                    Gui.Tooltip(string.Join("\n", capsules.Skip(count).Select(c => c.Text)));
                    clicked |= hit.Clicked();
                    draw.Text(new Vector2(x + 3.0f, MathF.Round(cell.Center.y - restSize.y * 0.5f)), Style.Color(hit.Hovered() ? StyleColor.Text : StyleColor.TextDim), rest);
                }
            }
            return clicked;
        }

        internal static void DrawTip(Painter draw, Rect body, Rect cell, in Capsule capsule)
        {
            float width = MathF.Min(MathF.Ceiling(WidthOf(capsule)), body.Width);
            float x = Math.Clamp(MathF.Round(cell.Center.x - width * 0.5f), body.min.x, body.max.x - width);
            draw.Layer(DrawLayer.Foreground);
            DrawCapsule(draw, Rect.FromXYWH(x, cell.max.y + 3.0f, width, CapsuleHeight), capsule, false);
            draw.Layer(DrawLayer.Panel);
        }

        private static string Describe(ActorID actor, in Capsule capsule, bool readOnly)
        {
            int trait = capsule.Trait;
            if (trait == Prefab)
                return DescribePrefab(actor);
            string name = NameOf(trait);
            if (readOnly)
                return capsule.IsOn ? name : "Left out of navmesh bakes";
            if (!capsule.IsOn)
                return "Left out of navmesh bakes. Click to turn it on";
            List<ActorID> all = Descendants(actor);
            int without = all.Count(a => !Has(a, trait));
            return all.Count == 0 ? name
                : without == 0 ? $"{name}: every actor under this one has it too"
                : $"{name}: {without} of {all.Count} actors under this one {(without == 1 ? "doesn't" : "don't")} have it. Click to add it to them";
        }

        private void Press(ActorID actor, int trait)
        {
            if (Has(actor, trait))
                Spread(actor, trait);
            else
                Change(actor, trait, true, false);
        }

        // Offers a trait the actor has to the children without it.
        private static void Spread(ActorID actor, int trait)
        {
            List<ActorID> all = Descendants(actor);
            List<ActorID> without = all.Where(a => !Has(a, trait)).ToList();
            if (without.Count == 0)
                return;
            string name = Short(NameOf(trait));
            Ask("Add Trait", $"Add \"{name}\" to the children?", $"{without.Count} of the {all.Count} actors under {Short(ActorTree.GetName(actor))} {(without.Count == 1 ? "doesn't" : "don't")} have it.",
                LookOf(trait), "Add to Children", all: () => Apply(without, trait, true), one: null);
        }

        // reopen: the + list asked, and comes back after the answer.
        private void Change(ActorID actor, int trait, bool on, bool reopen)
        {
            List<ActorID> all = Descendants(actor);
            List<ActorID> others = all.Where(a => Has(a, trait) != on).ToList();
            if (others.Count == 0)
            {
                Apply([actor], trait, on);
                return;
            }
            if (reopen)
                Gui.ClosePopup();
            string name = Short(NameOf(trait)), verb = on ? "Add" : "Remove";
            string have = on ? others.Count == 1 ? "doesn't have it" : "don't have it" : others.Count == 1 ? "has it" : "have it";
            Ask(verb + " Trait", $"{verb} \"{name}\" {(on ? "to" : "from")} the children too?", $"{others.Count} of the {all.Count} actors under {Short(ActorTree.GetName(actor))} {have}.",
                LookOf(trait), null, all: () => Apply([actor, .. others], trait, on), one: () => Apply([actor], trait, on), after: () => _openTraitMenu |= reopen);
        }

        // childrenLabel: the question is about the children only, answered with this button or Cancel.
        internal static void Ask(string title, string message, string detail, NodeLabelLook look, string? childrenLabel, Action all, Action? one, Action? after = null, string oneLabel = "This Actor Only")
        {
            bool childrenOnly = childrenLabel is not null || one is null;
            ConfirmDialog.Open(new ConfirmRequest
            {
                Title = title,
                Message = message,
                Detail = detail,
                DrawPreview = (draw, rect) => look.Draw(draw, rect.Center, 26.0f),
                NoLabel = "Cancel",
                YesLabel = childrenOnly ? childrenLabel ?? "Include Children" : oneLabel,
                AltLabel = childrenOnly ? null : "Include Children",
                Confirm = (childrenOnly ? all : one!) + after,
                Alt = childrenOnly ? null : all + after,
                Refuse = after,
            });
        }

        private static void Apply(IReadOnlyList<ActorID> actors, int trait, bool on)
        {
            bool set = on != (trait == Navmesh);
            foreach (ActorID actor in actors)
                ActorTree.SetTraits(actor, Bit(trait), set ? Bit(trait) : NodeTraits.None);
            Debug.Log($"[Debug] Inspector {(on ? "added" : "removed")} {NameOf(trait)} on {actors.Count} actor(s)");
        }

        internal static string Short(string name) => name.Length <= 28 ? name : name[..25].TrimEnd() + "...";

        // ------------------------------------------------------------
        // The + list
        // ------------------------------------------------------------
        private void DrawTraitMenu(ActorID actor)
        {
            if (_openTraitMenu)
            {
                _openTraitMenu = false;
                Gui.OpenPopup(TraitMenuId);
            }
            using var popup = Gui.Popup(TraitMenuId, _traitMenuAt, new Vector2(MenuWidth, 0.0f), 4.0f);
            if (!popup.IsOpen)
                return;
            int pressed = -1;
            Heading("Engine");
            DrawRows("##engine", 1, (draw, _, rect) => pressed = TraitRow(draw, rect, actor, Navmesh) ? Navmesh : pressed);
            Heading("Project");
            List<int> listed = TraitMaskField.Listed(ActorTree.GetTraits(actor));
            if (listed.Count == 0)
                Heading("No project traits yet");
            else
                DrawRows("##project", listed.Count, (draw, row, rect) => pressed = TraitRow(draw, rect, actor, listed[row]) ? listed[row] : pressed);
            if (EditButton("Edit Traits...", "Names, icons and colours of the project's traits"))
            {
                Gui.ClosePopup();
                ProjectSettingsDialog.Open(TraitProjectSettings.Id);
            }
            if (pressed >= 0)
                Change(actor, pressed, !Has(actor, pressed), true);
        }

        private static bool TraitRow(Painter draw, Rect rect, ActorID actor, int trait)
        {
            bool on = Has(actor, trait);
            string name = NameOf(trait);
            string tooltip = trait == Navmesh ? "Navmesh bakes read the actor's colliders" : on ? $"Remove {name}" : $"Add {name}";
            return NodeLabelRow.Draw(draw, "##row" + trait, rect, LookOf(trait), name, tooltip, on, ToggleDot.Check);
        }

        internal static void Heading(string text)
        {
            using var canvas = Gui.Canvas("##" + text, new Vector2(MathF.Max(Gui.AvailableSize.x, 100.0f), 18.0f));
            canvas.Draw.Text(new Vector2(2.0f, 1.0f), Style.Color(StyleColor.TextDim), text);
        }

        internal delegate void RowDrawer(Painter draw, int row, Rect rect);

        internal static void DrawRows(string id, int count, RowDrawer drawRow)
        {
            float height = count * NodeLabelRow.Step, width = MathF.Max(Gui.AvailableSize.x, 100.0f);
            using var area = Gui.ScrollArea(id, new Vector2(width, MathF.Min(height, MenuMaxHeight)));
            if (!area.IsOpen)
                return;
            width = MathF.Max(Gui.AvailableSize.x, 100.0f);
            using var canvas = Gui.Canvas("##rows", new Vector2(width, height));
            for (int i = 0; i < count; i++)
                drawRow(canvas.Draw, i, Rect.FromXYWH(0.0f, i * NodeLabelRow.Step, width, NodeLabelRow.Height));
        }

        internal static bool EditButton(string label, string tooltip)
        {
            float width = MathF.Max(Gui.AvailableSize.x, 100.0f);
            using var canvas = Gui.Canvas("##edit", new Vector2(width, NodeLabelRow.Height));
            return ToggleButton.Draw(canvas.Draw, "##edit_button", Rect.FromXYWH(0.0f, 0.0f, width, NodeLabelRow.Height), Icon.Settings, null, label, null, tooltip,
                false, true, ToggleDot.None).Clicked();
        }

        // ------------------------------------------------------------
        // Test hook
        // ------------------------------------------------------------
        private static bool Take(string command)
        {
            if (Hook != command)
                return false;
            Hook = null;
            return true;
        }

        // press.<trait> and remove.<trait> click a capsule, toggle.<trait> a row of the + list, set.<layer> one of the layer list.
        private void RunHook(ActorID actor, Rect plus, Vector2 at)
        {
            if (Take("menu"))
                OpenTraitMenu(new Rect(at + plus.min, at + plus.max));
            if (Hook?.Split('.') is not [string verb, string number] || !int.TryParse(number, out int value))
                return;
            Hook = null;
            if (!CanEdit(actor) || value == Prefab && verb != "set")
                return;
            switch (verb)
            {
                case "press":
                    Press(actor, value);
                    break;
                case "remove":
                    Change(actor, value, false, false);
                    break;
                case "toggle":
                    Change(actor, value, !Has(actor, value), false);
                    break;
                case "set":
                    PickLayer(actor, value);
                    break;
            }
        }
    }
}
