// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using xg;
using xg.editor;
using xg.imui;
using xg.math;
using xg.mcp;
using xgEditor.CoreCLR;

namespace xgMCP.CoreCLR
{
    // A context item with the icon the editor shows for it and a dim label (its kind).
    internal readonly record struct ContextChoice(ContextItem Item, Icon Icon, Color32 IconColor, string Kind);

    // Builds context items from the editor: actors, assets, the active scene and Console entries, and draws them as chips.
    internal static class ContextSources
    {
        public const float ChipHeight = 20.0f;
        private const float ChipGap = 4.0f;
        private const float RemoveWidth = 16.0f;
        private const int ConsoleChoices = 5;

        public static ContextChoice Actor(ActorID actor)
        {
            string name = ActorTree.GetName(actor);
            EditorScene? scene = SceneManager.SceneOfTree(actor);
            string sceneId = scene?.IdOf(actor) is string id ? $", sceneId {id}" : string.Empty;
            string where = scene is null ? " (not saved in a scene)" : $" in the scene {scene.Name}";
            string detail = $"Actor \"{name}\" (id {actor.Value}{sceneId}){where}";
            Color32 color = ArchetypeDriver.IsCompositionActor(actor) ? new Color32(106, 170, 90, 255) : Style.Color(StyleColor.IconObject);
            return new ContextChoice(new ContextItem(ContextKind.Actor, actor.Value.ToString(), name, detail), Icon.Actor, color, "Actor");
        }

        public static ContextChoice Asset(string path, AssetKind? known = null)
        {
            AssetKind kind = known ?? ProjectService.Assets?.Index.Find(path)?.Kind ?? AssetKind.Other;
            string label = AssetIndex.LabelOf(kind);
            string name = AssetNames.DisplayName(Path.GetFileName(path), kind == AssetKind.Folder);
            return new ContextChoice(new ContextItem(ContextKind.Asset, path, name, $"{label} asset {path}"), AssetIndex.IconOf(kind), AssetIndex.IconColorOf(kind), label);
        }

        public static ContextChoice Scene(EditorScene scene)
        {
            string path = scene.Path ?? string.Empty;
            string where = path.Length > 0 ? $" ({path})" : " (not saved yet)";
            string active = scene == SceneManager.Active ? ", the active scene" : string.Empty;
            string detail = $"Scene {scene.Name}{where}, {scene.Members.Count} actor(s){active}";
            return new ContextChoice(new ContextItem(ContextKind.Scene, path.Length > 0 ? path : "untitled:" + scene.Name, scene.Name, detail),
                Icon.Scene, Style.Color(StyleColor.IconWarning), "Scene");
        }

        public static ContextChoice Console(LogEntry entry)
        {
            string level = entry.Type.ToString();
            string label = $"{level}: {Cut(entry.FirstLine, 40)}";
            string context = entry.Context.Length > 0 ? $" ({entry.Context})" : string.Empty;
            string time = entry.Time.Length > 0 ? $" at {entry.Time}" : string.Empty;
            string detail = $"Console {level.ToLowerInvariant()}{time}{context}: {entry.Message.TrimEnd()}";
            if (entry.HasStackTrace)
                detail += "\n" + Cut(entry.StackTrace.TrimEnd(), 800);
            (Icon icon, Color32 color) = entry.Type switch
            {
                MessageType.Warning => (Icon.Warning, Style.Color(StyleColor.IconWarning)),
                MessageType.Error => (Icon.Error, Style.Color(StyleColor.IconMaterial)),
                MessageType.Critical => (Icon.Error, Style.Color(StyleColor.ActiveObject)),
                _ => (Icon.Info, Style.Color(StyleColor.Icon)),
            };
            return new ContextChoice(new ContextItem(ContextKind.Console, entry.Sequence.ToString(CultureInfo.InvariantCulture), label, detail), icon, color, "Console");
        }

        // The icon of a saved item, which only kept its kind, key and label.
        public static (Icon Icon, Color32 Color) IconOf(ContextItem item) => item.Kind switch
        {
            ContextKind.Actor => (Icon.Actor, Style.Color(StyleColor.IconObject)),
            ContextKind.Asset => Asset(item.Key) is var asset ? (asset.Icon, asset.IconColor) : default,
            ContextKind.Scene => (Icon.Scene, Style.Color(StyleColor.IconWarning)),
            _ => item.Label.StartsWith("Error", StringComparison.Ordinal) || item.Label.StartsWith("Critical", StringComparison.Ordinal)
                ? (Icon.Error, Style.Color(StyleColor.IconMaterial))
                : item.Label.StartsWith("Warning", StringComparison.Ordinal) ? (Icon.Warning, Style.Color(StyleColor.IconWarning)) : (Icon.Info, Style.Color(StyleColor.Icon)),
        };

        // What the + menu offers: the selection, the open scenes (active first) and the latest Console warnings and errors
        // (the latest entries when there are none).
        public static List<(string Section, List<ContextChoice> Choices)> MenuChoices()
        {
            List<(string, List<ContextChoice>)> sections = new();
            List<ContextChoice> selection = new();
            foreach (ActorID actor in Selection.Actors)
                if (ActorTree.GetName(actor).Length > 0)
                    selection.Add(Actor(actor));
            foreach (AssetRef asset in Selection.Assets)
                selection.Add(Asset(asset.Path));
            if (selection.Count > 0)
                sections.Add(("Selection", selection));
            List<ContextChoice> scenes = SceneManager.Scenes.OrderBy(s => s == SceneManager.Active ? 0 : 1).Select(Scene).ToList();
            if (scenes.Count > 0)
                sections.Add(("Scenes", scenes));
            IReadOnlyList<LogEntry> log = EditorLog.Entries;
            List<LogEntry> problems = new();
            for (int i = log.Count - 1; i >= 0 && problems.Count < ConsoleChoices; i--)
                if (log[i].Type is MessageType.Warning or MessageType.Error or MessageType.Critical)
                    problems.Add(log[i]);
            if (problems.Count == 0)
                for (int i = log.Count - 1; i >= 0 && problems.Count < 3; i--)
                    problems.Add(log[i]);
            if (problems.Count > 0)
                sections.Add((problems.Any(p => p.Type != MessageType.Info && p.Type != MessageType.Success) ? "Console Warnings and Errors" : "Console", problems.Select(Console).ToList()));
            return sections;
        }

        // Everything @ can complete: every named actor, then every asset file.
        public static List<ContextChoice> MentionCandidates()
        {
            List<ContextChoice> result = new();
            List<ActorID> roots = new();
            ActorTree.GetRoots(roots);
            Stack<ActorID> pending = new(roots.AsEnumerable().Reverse());
            List<ActorID> children = new();
            while (pending.Count > 0)
            {
                ActorID actor = pending.Pop();
                if (ActorTree.GetName(actor).Length > 0)
                    result.Add(Actor(actor));
                children.Clear();
                ActorTree.GetChildren(actor, children);
                for (int i = children.Count - 1; i >= 0; i--)
                    pending.Push(children[i]);
            }
            if (ProjectService.Assets?.Index is { } index)
                foreach (AssetEntry entry in index.Entries)
                    if (!entry.IsFolder)
                        result.Add(Asset(entry.RelPath, entry.Kind));
            return result;
        }

        public static float MeasureChips(IReadOnlyList<ContextItem> items, float width, bool removable)
        {
            if (items.Count == 0)
                return 0.0f;
            Layout(items, width, removable, out float height);
            return height;
        }

        // Chips that wrap onto more rows. Returns the index whose x was clicked, or -1.
        public static int DrawChips(Painter draw, string id, Vector2 origin, IReadOnlyList<ContextItem> items, float width, bool removable)
        {
            Rect[] places = Layout(items, width, removable, out _);
            int removed = -1;
            float textY = MathF.Round((ChipHeight - Gui.MeasureText("A").y) * 0.5f);
            for (int i = 0; i < items.Count; i++)
            {
                ContextItem item = items[i];
                Rect r = Rect.FromXYWH(origin.x + places[i].min.x, origin.y + places[i].min.y, places[i].Size.x, ChipHeight);
                draw.RectFilled(r, new Color32(255, 255, 255, 18), 3.0f);
                draw.Rect(r, new Color32(255, 255, 255, 28), 3.0f);
                (Icon icon, Color32 color) = IconOf(item);
                draw.Icon(icon, new Vector2(r.min.x + 11.0f, r.min.y + ChipHeight * 0.5f), 12.0f, color);
                float labelRight = r.max.x - 6.0f - (removable ? RemoveWidth : 0.0f);
                draw.Text(new Vector2(r.min.x + 21.0f, r.min.y + textY), Style.Color(StyleColor.Text), Fit(item.Label, labelRight - r.min.x - 21.0f));
                if (!removable)
                    continue;
                Rect x = Rect.FromXYWH(r.max.x - RemoveWidth - 2.0f, r.min.y + 2.0f, RemoveWidth, ChipHeight - 4.0f);
                Result hit = Gui.HitArea(id + i, x);
                Gui.Tooltip("Remove");
                draw.Icon(Icon.WinClose, x.Center, 9.0f, hit.Hovered() ? Style.Color(StyleColor.Text) : Style.Color(StyleColor.TextDim));
                if (hit.Clicked())
                    removed = i;
            }
            return removed;
        }

        private static Rect[] Layout(IReadOnlyList<ContextItem> items, float width, bool removable, out float height)
        {
            Rect[] places = new Rect[items.Count];
            float x = 0.0f;
            float y = 0.0f;
            float max = MathF.Max(width, 60.0f);
            for (int i = 0; i < items.Count; i++)
            {
                float w = MathF.Min(Gui.MeasureText(items[i].Label).x + 27.0f + (removable ? RemoveWidth : 0.0f), MathF.Min(max, 240.0f));
                if (x > 0.0f && x + w > max)
                {
                    x = 0.0f;
                    y += ChipHeight + ChipGap;
                }
                places[i] = Rect.FromXYWH(x, y, w, ChipHeight);
                x += w + ChipGap;
            }
            height = y + ChipHeight;
            return places;
        }

        public static string Fit(string text, float width)
        {
            if (width <= 0.0f)
                return string.Empty;
            if (Gui.MeasureText(text).x <= width)
                return text;
            int low = 0;
            int high = text.Length;
            while (low < high)
            {
                int middle = (low + high + 1) / 2;
                if (Gui.MeasureText(string.Concat(text.AsSpan(0, middle), "...")).x <= width)
                    low = middle;
                else
                    high = middle - 1;
            }
            return low == 0 ? string.Empty : string.Concat(text.AsSpan(0, low), "...");
        }

        private static string Cut(string text, int length) => text.Length <= length ? text : text[..(length - 3)] + "...";
    }
}
