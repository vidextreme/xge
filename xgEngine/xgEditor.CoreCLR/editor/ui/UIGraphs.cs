// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.ui;

namespace xgEditor.CoreCLR
{
    // What ties a UI Document and its Choreo Graph together in the editor.
    public static class UIGraphs
    {
        private const int KeepMs = 500;
        private static readonly Dictionary<string, (long Read, string? Document)> _documents = new(StringComparer.Ordinal);

        // The document whose elements the Step values being drawn name; null when it isn't known.
        internal static UIDocumentData? Shown;

        // The GUID of the UI Document that has this graph, or null.
        public static string? DocumentGuid(string graph)
        {
            if (graph.Length == 0 || ProjectService.Assets is not { } assets)
                return null;
            long now = Environment.TickCount64;
            if (_documents.TryGetValue(graph, out (long Read, string? Document) known) && now - known.Read < KeepMs)
                return known.Document;
            string? found = null;
            foreach (AssetEntry entry in assets.Index.Entries)
                if (entry.Kind == AssetKind.UIDocument && assets.GuidOf(entry.RelPath) is { } guid && UIAssetReader.Document(guid)?.Graph == graph)
                {
                    found = guid;
                    break;
                }
            _documents[graph] = (now, found);
            return found;
        }

        public static UIDocumentData? DocumentOf(string graph) => DocumentGuid(graph) is { } guid ? UIAssetReader.Document(guid) : null;

        // A graph of a UI Document opens in the UI Designer, the others in the Choreo Graph Editor.
        public static void OpenGraph(string path)
        {
            if (ProjectService.Assets is { } assets && assets.GuidOf(path) is { } graph && DocumentGuid(graph) is { } document && assets.PathOf(document) is { } owner)
                UIDesignerPanel.Open(owner).ShowGraph(true);
            else
                ChoreoGraphEditorPanel.Open(path);
        }

        [ContextMenuButton("Open in Choreo Graph Editor", Sources = "navigator", Category = "Scene", Group = "Assets", Priority = 42, Icon = nameof(Icon.Graph), Validate = nameof(IsGraph), Tooltip = "The graph of a UI Document opens in the UI Designer otherwise")]
        public static void OpenInGraphEditor()
        {
            if (SelectedGraph() is { } path)
                ChoreoGraphEditorPanel.Open(path);
        }

        private static string? SelectedGraph() => Selection.Objects.OfType<AssetRef>().Select(a => a.Path).FirstOrDefault(ChoreoGraphAsset.IsChoreoGraph);

        [ToolValidator]
        public static ToolUsability IsGraph() => SelectedGraph() is not null ? ToolUsability.Usable : ToolUsability.NotApplicable;

        // An element by its id, else by its name.
        public static UIElementData? Find(UIDocumentData document, string element) => document.Find(element) ?? document.Elements.FirstOrDefault(e => e.Name.Length > 0 && e.Name == element);

        // The signals of a Choreo Graph; null when it can't be read.
        public static IReadOnlyCollection<string>? SignalsOf(string graph) =>
            ChoreoGraphFiles.Get(graph) is { } data ? ChoreoScripts.Catalog.SignalEnum(data.Signals)?.Values.Select(v => v.Name).ToArray() ?? Array.Empty<string>() : null;

        // A new graph for a document: real time, on the document's own actor, with its slots and the usual menu signals.
        public static ChoreoGraphData Create(UIDocumentData document)
        {
            ChoreoGraphData graph = ChoreoGraphData.Create();
            graph.Time = ChoreoTime.Unscaled;
            graph.Signals = StepCatalog.KeyOf(typeof(MenuSignal));
            graph.Slots.Find(s => s.IsSelf)!.Type = StepCatalog.KeyOf(typeof(UIDocument));
            foreach (UISlotData slot in document.Slots.Where(s => !s.IsSelf && !s.IsItem))
                graph.Slots.Add(new ChoreoSlot { Name = slot.Name, Type = slot.Type, Description = slot.Description, FilledBy = ChoreoSlotSource.Code, Required = false });
            return graph;
        }

        // The states a Step can set on a document's elements.
        internal static List<string> States(UIDocumentData document)
        {
            UITheme theme = UIAssetReader.ThemeOf(document);
            List<string> states = theme.Styles.SelectMany(s => s.States.Keys).Concat(document.Elements.SelectMany(e => e.States.Keys))
                .Where(s => !UICatalog.TryState(s, out _)).Append(nameof(UIState.Disabled)).Distinct(StringComparer.Ordinal).ToList();
            theme.Release();
            return states;
        }

        internal static List<string> Controls(UIDocumentData document)
        {
            if (document.Controls.Length == 0 || ProjectService.Assets is not { } assets || assets.PathOf(document.Controls) is not { } path)
                return new List<string>();
            try
            {
                return ControlProfileAsset.Parse(File.ReadAllText(assets.FullPath(path))).Data.Controls.Select(c => c.Key).ToList();
            }
            catch (Exception e) when (e is IOException or System.Text.Json.JsonException or InvalidDataException or UnauthorizedAccessException)
            {
                return new List<string>();
            }
        }
    }

    // An element of the document that has the graph, else its name.
    [CustomPropertyDrawer(typeof(UIElementRef))]
    public sealed class UIElementRefDrawer : PropertyDrawer
    {
        public override void OnGUI(SerializedProperty property, string label)
        {
            string id = property.Value is { } value && SerializedValues.Write(value) is JsonValue saved && saved.TryGetValue(out string? text) ? text : string.Empty;
            string edited = id;
            if (UIGraphs.Shown is not { } document)
            {
                if (!ChoreoFields.Text($"uielement_{property.Name}", label, id, out edited))
                    return;
            }
            else
            {
                List<UIElementData> elements = document.Elements.ToList();
                int at = id.Length == 0 ? 0 : UIGraphs.Find(document, id) is { } found ? elements.IndexOf(found) + 1 : -1;
                List<string> names = elements.Select(e => e.Title).Prepend("None").ToList();
                if (at < 0)
                {
                    names.Add($"missing ({id})");
                    at = names.Count - 1;
                }
                if (!ChoreoFields.Combo(label, at, names, out int picked) || picked > elements.Count)
                    return;
                edited = picked == 0 ? string.Empty : elements[picked - 1].Id;
            }
            property.Value = SerializedValues.Read(property.LiveFieldType, JsonValue.Create(edited));
        }
    }

    // A control or state by name, picked from those the document knows.
    [CustomPropertyDrawer(typeof(UINameAttribute))]
    public sealed class UINameDrawer : PropertyDrawer
    {
        public override void OnGUI(SerializedProperty property, string label)
        {
            string current = property.Value as string ?? string.Empty;
            bool state = (Attribute as UINameAttribute)?.Kind == UINameKind.State;
            List<string> known = UIGraphs.Shown is not { } document ? new List<string>() : state ? UIGraphs.States(document) : UIGraphs.Controls(document);
            string edited = current;
            if (known.Count == 0)
            {
                if (ChoreoFields.Text($"uiname_{property.Name}", label, current, out edited))
                    property.Value = edited;
                return;
            }
            if (current.Length > 0 && !known.Contains(current))
                known.Add(current);
            known.Insert(0, "None");
            if (ChoreoFields.Combo(label, current.Length == 0 ? 0 : known.IndexOf(current), known, out int picked))
                property.Value = picked == 0 ? string.Empty : known[picked];
        }
    }

    // The properties an Animate Step moves, each with where it starts and ends.
    [CustomPropertyDrawer(typeof(UIMoves))]
    public sealed class UIMovesDrawer : PropertyDrawer
    {
        private static readonly UIFields _fields = new();

        public override void OnGUI(SerializedProperty property, string label)
        {
            JsonObject json = property.Value is { } value && SerializedValues.Write(value) is JsonObject written ? written : new JsonObject();
            List<UIPropertyDef> all = UICatalog.Properties.Where(p => p.Has(UIPropertyFlags.Animatable)).ToList();
            List<(string Name, JsonObject Move)> moves = json.Select(m => (m.Key, m.Value as JsonObject ?? new JsonObject())).Select(m => (m.Key, (JsonObject)m.Item2.DeepClone())).ToList();
            bool changed = false;
            using (Gui.Font(FontStyle.Bold))
                Gui.Label(label);
            for (int i = 0; i < moves.Count; i++)
            {
                (string name, JsonObject move) = moves[i];
                if (UICatalog.Find(name) is not { } def)
                    continue;
                List<UIPropertyDef> free = all.Where(p => p.Name == name || !json.ContainsKey(p.Name)).ToList();
                using (Gui.Id($"move{i}"))
                {
                    if (ChoreoFields.Combo("Property", free.FindIndex(p => p.Name == name), free.Select(p => p.Label).ToList(), out int picked))
                    {
                        moves[i] = (free[picked].Name, new JsonObject());
                        changed = true;
                        break;
                    }
                    changed |= End(def, move, "from", "From", "Off: it starts at what is shown", $"{property.Name}/{name}");
                    changed |= End(def, move, "to", "To", "Off: it ends at the element's own value, and its style counts again", $"{property.Name}/{name}");
                    if (ChoreoFields.Buttons("##remove", (Icon.Trash, $"Remove {def.Label}", "It isn't moved any more", moves.Count > 1)) == 0)
                    {
                        moves.RemoveAt(i);
                        changed = true;
                        break;
                    }
                }
            }
            if (ChoreoFields.Buttons("##add", (Icon.Plus, "Add Property", "Moves another property of the element at the same time", moves.Count < all.Count)) == 0
                && all.Find(p => !moves.Exists(m => m.Name == p.Name)) is { } next)
            {
                moves.Add((next.Name, new JsonObject()));
                changed = true;
            }
            if (changed)
                property.Value = SerializedValues.Read(property.LiveFieldType, new JsonObject(moves.Select(m => KeyValuePair.Create(m.Name, (JsonNode?)m.Move.DeepClone()))));
        }

        private static bool End(UIPropertyDef def, JsonObject move, string key, string label, string tooltip, string id)
        {
            bool set = move[key] is not null, changed = false;
            if (Gui.Checkbox(label, ref set))
            {
                if (set)
                    move[key] = UICatalog.Write(def, UICatalog.DefaultOf(UIElementType.Button, def.Id));
                else
                    move.Remove(key);
                changed = true;
            }
            Gui.Tooltip(tooltip);
            if (move[key] is not { } value)
                return changed;
            JsonNode? edited = null;
            bool typed = UICatalog.TokenOf(def, value) is not null ? ChoreoFields.Text($"{id}/{key}", "  Token", value.GetValue<string>(), out string token) && Edited(token, out edited)
                : _fields.Value($"{id}/{key}", def, "  Value", value, out edited);
            if (!typed)
                return changed;
            move[key] = edited?.DeepClone();
            return true;
        }

        private static bool Edited(string token, out JsonNode? edited)
        {
            edited = JsonValue.Create(token);
            return true;
        }
    }
}
