// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;

namespace xgEditor.CoreCLR
{
    // Open Choreo Graphs (with their tags and the Step assets changed there) and Step assets. Play mode suspends the
    // editor's undo, so Playing takes over for the Choreo Graph Editor and the UI editors until play stops.
    internal sealed class ChoreoUndoSource : IUndoSource
    {
        private static readonly ConditionalWeakTable<IAssetDriver, string> _keys = new();
        private static int _next;
        private static UndoSystem? _playing;

        // The undo the Choreo Graph Editor uses now.
        public static UndoSystem? Current => PlayMode.IsActive ? Playing : SceneUndo.System;

        // What Undo and Redo use while one of these editors has the focus during play.
        public static UndoSystem? InPlay() => PlayMode.IsActive && ImUI.FocusedPanel is ChoreoGraphEditorPanel or UIDesignerPanel or UIThemeEditorPanel ? Current : null;

        private static UndoSystem Playing
        {
            get
            {
                if (_playing is null)
                {
                    _playing = new UndoSystem { Suspended = () => !PlayMode.IsActive };
                    _playing.AddSource(new ChoreoUndoSource());
                    _playing.AddSource(new UIUndoSource());
                    if (Subsystem.Get<Tools>() is { } tools)
                        _playing.Changed += tools.Invalidate;
                }
                return _playing;
            }
        }

        // Once a frame.
        public static void Update()
        {
            if (PlayMode.IsActive)
                Playing.Tick();
            else if (_playing is not null)
                _playing = null;
        }

        // Inside a GUI pass.
        public static void SampleInput()
        {
            if (PlayMode.IsActive)
                Playing.SampleInput();
        }

        public void Collect(List<(UndoScope Scope, string State)> states, bool poll)
        {
            foreach (IAssetDriver driver in AssetDrafts.All)
                if (driver is ChoreoGraphDriver { Error: null } graph)
                    states.Add((ScopeOf(graph), graph.State()));
                else if (driver is ChoreoStepDriver { Error: null } step)
                    states.Add((ScopeOf(step), step.Asset.ContentJSON()));
        }

        public bool IsBusy(UndoScope scope) => false;

        public void Restore(UndoScope scope, string state)
        {
            switch (Find(scope))
            {
                case ChoreoGraphDriver graph:
                    graph.RestoreState(state);
                    break;
                case ChoreoStepDriver step:
                    step.Restore(state);
                    break;
            }
        }

        public static UndoScope ScopeOf(IAssetDriver driver)
        {
            string key = _keys.GetValue(driver, _ => $"choreo#{++_next}");
            return new UndoScope(UndoScopeKind.Asset, key, $"Asset: {Path.GetFileNameWithoutExtension(driver.Path)}");
        }

        private static IAssetDriver? Find(UndoScope scope)
        {
            foreach (IAssetDriver driver in AssetDrafts.All)
                if (_keys.TryGetValue(driver, out string? key) && key == scope.Key)
                    return driver;
            return null;
        }

        public string Describe(UndoScope scope, string before, string after)
        {
            if (Find(scope) is ChoreoStepDriver step)
                return $"Edit {step.Name}";
            (ChoreoGraphAsset was, string[] wasTags, Dictionary<string, string> wasSteps) = ChoreoGraphDriver.ReadState(before);
            (ChoreoGraphAsset now, string[] nowTags, Dictionary<string, string> nowSteps) = ChoreoGraphDriver.ReadState(after);
            if (!wasTags.SequenceEqual(nowTags))
                return nowTags.Except(wasTags).FirstOrDefault() is { } added ? $"Add Tag {added}" : wasTags.Except(nowTags).FirstOrDefault() is { } gone ? $"Remove Tag {gone}" : "Edit Tags";
            ChoreoScope names = new(now.Data, ChoreoScripts.Catalog, _ => null, ChoreoGraphDriver.StepName);
            return Describe(was.Data, now.Data, names) ?? (wasSteps.Count != nowSteps.Count ? "Edit Step Asset" : $"Edit {scope.Display.Replace("Asset: ", string.Empty)}");
        }

        private static string? Describe(ChoreoGraphData was, ChoreoGraphData now, ChoreoScope names)
        {
            string Title(ChoreoNode node) => names.TitleOf(node);
            Dictionary<string, ChoreoNode> old = was.Nodes.ToDictionary(n => n.Id), current = now.Nodes.ToDictionary(n => n.Id);
            List<ChoreoNode> added = now.Nodes.Where(n => !old.ContainsKey(n.Id)).ToList(), removed = was.Nodes.Where(n => !current.ContainsKey(n.Id)).ToList();
            if (added.Count > 0 && removed.Count == 0)
                return added.Count == 1 ? $"Add {Title(added[0])}" : $"Add {added.Count} Nodes";
            if (removed.Count > 0 && added.Count == 0)
                return removed.Count == 1 ? $"Remove {Title(removed[0])}" : $"Remove {removed.Count} Nodes";
            if (was.Pages.Count != now.Pages.Count)
                return now.Pages.Count > was.Pages.Count ? $"Add Page {now.Pages[^1].Name}" : "Remove Page";
            foreach (ChoreoPage page in now.Pages)
                if (was.FindPage(page.Id) is { } before && before.Name != page.Name)
                    return $"Rename {before.Name} to {page.Name}";
            if (was.Slots.Count != now.Slots.Count)
                return now.Slots.Count > was.Slots.Count ? $"Add Slot {now.Slots[^1].Name}" : "Remove Slot";
            foreach (ChoreoSlot slot in now.Slots)
                if (was.FindSlot(slot.Id) is { } before && !Same(before, slot))
                    return before.Name != slot.Name ? $"Rename {before.Name} to {slot.Name}" : $"Edit Slot {slot.Name}";
            if (was.Blackboard.Count != now.Blackboard.Count)
                return now.Blackboard.Count > was.Blackboard.Count ? $"Add {now.Blackboard[^1].Name}" : "Remove Blackboard Entry";
            foreach (ChoreoEntry entry in now.Blackboard)
                if (was.FindEntry(entry.Id) is { } before && !Same(before, entry))
                    return before.Name != entry.Name ? $"Rename {before.Name} to {entry.Name}" : before.Type != entry.Type ? $"Change {entry.Name} to {entry.Type}" : $"Edit {entry.Name}";
            if (was.Signals != now.Signals)
                return now.Signals.Length == 0 ? "Remove Signals" : $"Use {ChoreoCatalog.ShortName(now.Signals)}";
            List<ChoreoNode> edited = new();
            List<ChoreoNode> moved = new();
            foreach (ChoreoNode node in now.Nodes)
            {
                ChoreoNode before = old[node.Id];
                JsonObject a = ChoreoGraphData.NodeToJSON(before, false), b = ChoreoGraphData.NodeToJSON(node, false);
                if (JsonNode.DeepEquals(a, b))
                    continue;
                (before.X, before.Y) = (node.X, node.Y);
                (JsonNode.DeepEquals(ChoreoGraphData.NodeToJSON(before, false), b) ? moved : edited).Add(node);
            }
            if (edited.Count > 0)
                return edited.Count == 1 ? $"Edit {Title(edited[0])}" : $"Edit {edited.Count} Nodes";
            if (moved.Count > 0 && !JsonNode.DeepEquals(was.ToJSON()["comments"], now.ToJSON()["comments"]))
                return "Move Comment";
            if (moved.Count > 0)
                return moved.Count == 1 ? $"Move {Title(moved[0])}" : $"Move {moved.Count} Nodes";
            if (was.Wires.Count != now.Wires.Count)
                return now.Wires.Count > was.Wires.Count ? "Add Wire" : "Remove Wire";
            if (was.Comments.Count != now.Comments.Count)
                return now.Comments.Count > was.Comments.Count ? "Add Comment" : "Remove Comment";
            if (was.WhilePlaying != now.WhilePlaying)
                return "Edit Start";
            JsonObject oldJSON = was.ToJSON(), newJSON = now.ToJSON();
            return !JsonNode.DeepEquals(oldJSON["comments"], newJSON["comments"]) ? "Edit Comment" : !JsonNode.DeepEquals(oldJSON["wires"], newJSON["wires"]) ? "Edit Wire" : null;
        }

        private static bool Same(ChoreoSlot a, ChoreoSlot b) => a.Name == b.Name && a.Description == b.Description && a.Type == b.Type && a.Many == b.Many && a.Required == b.Required && a.FilledBy == b.FilledBy;

        private static bool Same(ChoreoEntry a, ChoreoEntry b) => a.Name == b.Name && a.Type == b.Type && a.Tooltip == b.Tooltip && JsonNode.DeepEquals(a.Value, b.Value);
    }
}
