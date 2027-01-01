// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // Hook XG_UI_TEST_UNDO=<step>,<step>,...: one step every 40 frames from frame 300, the state logged 30 frames after
    // each. Steps: select:<actor>, rename:<actor>=<name>, create:<name>, destroy:<actor>, move:<actor>=x;y;z,
    // scenemood:<mood path> (the active scene's mood), traits:<actor>=<bits>, layer:<actor>=<layer>,
    // label:traits.<number>=<name>[;<icon>;<#rrggbb>] (also layers.; its Project Settings page is open), applysettings,
    // header:toggle|menu|layermenu|press.<trait>|remove.<trait>|toggle.<trait>|set.<layer> (the Inspector's actor header),
    // state:<actor> (logs its traits, layer and Active), undo, redo, run:Undo|Redo (the ribbon commands), jump=<cursor>, clear, open (the History panel), quit.
    // Drafts: asset:<path> (selects it), roundtrip (puts back the state of every open draft and compares), set:<draft name>/<member>.<member>=<JSON value> (edits one), save:<draft name>, openasset:<path>, openkits,
    // newbus:<bus>, renamebus:<bus>=<name>, savemixer, saveevents.
    // Files: newmaterial:<path>, newfolder:<path>, renameasset:<path>=<name>, tag|untag:<path>=<tag>, bookmark:<path>, addprofile:<name>,
    // renameprofile:<name>=<name>, removeprofile:<name>, activeprofile:<name>, newevent|removeevent:<Event ID>.
    internal static class UndoTest
    {
        private const int StartFrame = 300;
        private const int StepFrames = 40;
        private const int LogDelay = 30;

        private static readonly string[]? _steps = Environment.GetEnvironmentVariable("XG_UI_TEST_UNDO") is { Length: > 0 } hook ? hook.Split(',') : null;
        private static int _frame;
        private static HistoryPanel? _focus;
        private static readonly List<string> _paths = new();
        private static string? _watched;

        public static void Update()
        {
            if (_steps is null)
                return;
            _frame++;
            int offset = _frame - StartFrame;
            if (offset < 0)
                return;
            int index = offset / StepFrames;
            if (index >= _steps.Length)
                return;
            if (_focus is not null && offset % StepFrames == 5)
            {
                _focus.Focus();
                _focus = null;
            }
            if (offset % StepFrames == 0)
            {
                Debug.Log($"[Undo] Test step {index + 1}: {_steps[index]}");
                Run(_steps[index].Trim());
            }
            else if (offset % StepFrames == LogDelay)
            {
                Dump();
            }
        }

        private static void Run(string step)
        {
            UndoSystem? undo = SceneUndo.System;
            string verb = step.Split(':', '=')[0];
            string rest = step.Length > verb.Length ? step[(verb.Length + 1)..] : string.Empty;
            switch (verb)
            {
                case "select":
                    if (Find(rest) is ActorID selected)
                        Selection.Set(selected);
                    break;
                case "rename":
                    if (rest.Split('=') is [string from, string to] && Find(from) is ActorID renamed)
                        SceneManager.Rename(renamed, to);
                    break;
                case "create":
                    SceneManager.CreateActor(rest);
                    break;
                case "destroy":
                    if (Find(rest) is ActorID doomed)
                        SceneManager.Destroy(doomed);
                    break;
                case "move":
                    if (rest.Split('=') is [string name, string position] && Find(name) is ActorID moved && Transform.Exists(moved))
                    {
                        float[] p = position.Split(';').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                        TransformData local = Transform.Of(moved).Local;
                        local.Position = new xg.math.Vector3(p[0], p[1], p[2]);
                        Transform.Of(moved).Local = local;
                    }
                    break;
                case "traits":
                    if (rest.Split('=') is [string marked, string bits] && Find(marked) is ActorID marks)
                        ActorTree.SetTraits(marks, ActorTree.Settable, (NodeTraits)uint.Parse(bits));
                    break;
                case "layer":
                    if (rest.Split('=') is [string placed, string layer] && Find(placed) is ActorID layered)
                        ActorTree.SetLayer(layered, uint.Parse(layer));
                    break;
                case "header":
                    NodeHeader.Hook = rest;
                    break;
                case "applysettings":
                    ProjectSettingsDialog.ApplyAll();
                    break;
                case "label":
                    if (rest.Split('=') is [string labelled, string label] && labelled.Split('.') is [string labels, string number]
                        && UndoDrafts.All.OfType<NodeLabelPage.Driver>().FirstOrDefault(d => d.Read().Key == labels) is { } page)
                        page.Change(int.Parse(number), l =>
                        {
                            string[] parts = label.Split(';');
                            l.Name = parts[0];
                            if (parts.Length == 3)
                                l.EditorIcon = new EditorIcon(parts[1], parts[2]);
                        });
                    else
                        Debug.LogWarning($"[Undo] Test: no open settings page for {rest}");
                    break;
                case "state":
                    if (Find(rest) is ActorID shown)
                        Debug.Log($"[Undo] Test: {rest} traits {(uint)(ActorTree.GetTraits(shown) & ActorTree.Settable)}, layer {ActorTree.GetLayer(shown)}, active {ActorTree.IsActiveSelf(shown)}");
                    break;
                case "material":
                    if (rest.Split('=') is [string target, string material] && Find(target) is ActorID painted)
                        MaterialDropPreview.Apply(painted, null, material);
                    break;
                case "matparam":
                    if (rest.Split('=') is [string asset, string param, string values]
                        && AssetDrafts.All.OfType<MaterialDriver>().FirstOrDefault(d => d.Path == asset) is { } edited)
                        edited.SetParam(param, values.Split(';').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray());
                    else
                        Debug.LogWarning($"[Undo] Test: no open material editor for {rest}");
                    break;
                case "scenemood":
                    if (SceneManager.Active is { } scene)
                        SceneManager.EditSettings(scene, s => s.Mood = ProjectService.Assets?.GuidOf(rest) ?? string.Empty);
                    break;
                case "undo":
                    undo?.Undo();
                    break;
                case "redo":
                    undo?.Redo();
                    break;
                case "jump":
                    undo?.JumpTo(int.Parse(rest));
                    break;
                case "run":
                    if (Subsystem.Get<Tools>() is { } tools && !tools.TryRun($"xg.editor.UndoCommands.{rest}", null, out string error))
                        Debug.LogWarning($"[Undo] Test: {rest} refused: {error}");
                    break;
                case "clear":
                    undo?.Clear();
                    break;
                case "open":
                    if (Subsystem.Get<Tools>()?.OpenPanel<HistoryPanel>() is { } panel)
                        _focus = panel;
                    break;
                case "quit":
                    ScriptRuntime.RequestQuit();
                    break;
                case "asset":
                    Selection.Set(new AssetRef(rest));
                    break;
                case "openasset":
                    if (PrefabAsset.IsPrefab(rest))
                        PrefabEditorPanel.Open(rest);
                    else if (ChoreoGraphAsset.IsChoreoGraph(rest))
                        ChoreoGraphEditorPanel.Open(rest);
                    else if (DispatchGraphAsset.IsDispatchGraph(rest))
                        DispatchGraphPanel.OpenGraph(rest);
                    else if (UIAssetFiles.IsTheme(rest))
                        UIThemeEditorPanel.Open(rest);
                    else
                        UIDesignerPanel.Open(rest);
                    break;
                case "openkits":
                    Subsystem.Get<Tools>()?.OpenPanel<KitsPanel>();
                    break;
                case "newbus":
                    AudioMixerDriver.Shared.Draft.Create(rest, AudioMixer.Master);
                    AudioMixerDriver.Shared.Changed();
                    break;
                case "renamebus" when rest.Split('=') is [string bus, string busName]:
                    AudioMixerDriver.Shared.Draft.Rename(bus, busName);
                    AudioMixerDriver.Shared.Changed();
                    break;
                case "saveevents":
                    AudioEventsDriver.Shared.Save();
                    break;
                case "savemixer":
                    AudioMixerDriver.Shared.Save();
                    break;
                case "save":
                    if (UndoDrafts.All.FirstOrDefault(d => d.UndoName == rest && d is IToolDriver) is IToolDriver saved)
                        saved.Apply();
                    break;
                case "roundtrip":
                    foreach (IUndoDraft draft in UndoDrafts.All)
                        RoundTrip(draft);
                    break;
                case "set":
                    Set(rest);
                    break;
                case "newmaterial":
                    using (AssetUndo.Group($"Create Material {AssetNames.DisplayName(rest)}"))
                    {
                        _paths.Add(rest);
                        if (AssetTemplates.CreateMaterial(rest[..rest.LastIndexOf('/')], rest[(rest.LastIndexOf('/') + 1)..]) is { } made)
                            AssetUndo.Created(made);
                    }
                    break;
                case "newfolder":
                    _paths.Add(rest);
                    AssetUndo.CreateFolder(rest[..rest.LastIndexOf('/')], rest[(rest.LastIndexOf('/') + 1)..], out _);
                    break;
                case "renameasset" when rest.Split('=') is [string path, string newName]:
                    _paths.Add(path);
                    _paths.Add(path[..(path.LastIndexOf('/') + 1)] + newName);
                    if (AssetUndo.Rename(path, newName) is { } failed)
                        Debug.LogWarning($"[Undo] Test: {failed}");
                    break;
                case "tag" when rest.Split('=') is [string tagged, string tag]:
                    _paths.Add(tagged);
                    ProjectService.Assets?.Tags.Add(tagged, tag);
                    break;
                case "untag" when rest.Split('=') is [string untagged, string old]:
                    _paths.Add(untagged);
                    ProjectService.Assets?.Tags.Remove(untagged, old);
                    break;
                case "bookmark":
                    ProjectService.Assets?.Bookmarks.AddItem(rest);
                    break;
                case "addprofile":
                    BuildProfiles.Add(BuildProfiles.Current!, BuildProfile.Create(rest, BuildProfile.CurrentSystem, true));
                    break;
                case "renameprofile" when rest.Split('=') is [string profile, string renamedTo] && BuildProfiles.Current?.Find(profile) is { } entry:
                    BuildProfileCommands.RenameTo(BuildProfiles.Current, entry, renamedTo);
                    break;
                case "removeprofile" when BuildProfiles.Current?.Find(rest) is { } removed:
                    BuildProfiles.Remove(BuildProfiles.Current, removed);
                    break;
                case "activeprofile" when BuildProfiles.Current?.Find(rest) is { } active:
                    BuildProfiles.SetActive(active);
                    break;
                case "newevent":
                    AudioEventsDriver.Shared.Create(rest, out _);
                    break;
                case "removeevent" when AudioEventLibrary.FindId(rest) is { } removedEvent:
                    AudioEventsDriver.Shared.Delete(removedEvent.Guid);
                    break;
                default:
                    Debug.LogWarning($"[Undo] Test: unknown step {step}");
                    break;
            }
        }

        private static void RoundTrip(IUndoDraft draft)
        {
            string name = $"{draft.UndoKind}: {draft.UndoName} ({draft.GetType().Name})";
            if (draft.CaptureUndo() is not { } before)
            {
                Debug.Log($"[Undo] Test round trip {name}: nothing to keep");
                return;
            }
            draft.RestoreUndo(before);
            string? after = draft.CaptureUndo();
            bool pending = draft is IToolDriver { HasPendingChanges: true };
            if (after == before && !pending)
                Debug.Log($"[Undo] Test round trip {name}: same, {before.Length} characters");
            else
                Debug.LogWarning($"[Undo] Test round trip {name}: DIFFERS, pending {pending}: {UndoLabels.Describe(draft.UndoName, before, after ?? "{}")}");
        }

        private static void Set(string text)
        {
            int slash = text.IndexOf('/'), equals = text.IndexOf('=');
            string name = text[..slash];
            _watched = name;
            if (AudioEventLibrary.Entries.FirstOrDefault(e => e.Id == name) is { } audioEvent)
                AudioEventsDriver.Shared.Draft(audioEvent.Guid);
            if (UndoDrafts.All.FirstOrDefault(d => d.UndoName == name && d.CaptureUndo() is not null) is not { } draft)
            {
                Debug.LogWarning($"[Undo] Test: no open draft {name}");
                return;
            }
            JsonNode root = JsonNode.Parse(draft.CaptureUndo()!)!, node = root;
            string[] members = text[(slash + 1)..equals].Split('.');
            foreach (string member in members[..^1])
                node = int.TryParse(member, out int index) ? node[index]! : node[member]!;
            node[members[^1]] = JsonNode.Parse(text[(equals + 1)..]);
            draft.RestoreUndo(root.ToJsonString());
        }

        private static ActorID? Find(string name)
        {
            foreach (EditorScene scene in SceneManager.Scenes)
                foreach (ulong id in scene.Members.Keys)
                    if (ActorTree.GetName(new ActorID(id)) == name)
                        return new ActorID(id);
            Debug.LogWarning($"[Undo] Test: no actor named {name}");
            return null;
        }

        private static void Dump()
        {
            foreach (string path in _paths.Distinct())
                if (ProjectService.Assets is { } assets)
                    Debug.Log($"[Undo] Test file {path}: {(Path.Exists(assets.FullPath(path)) ? "exists" : "missing")}, GUID {assets.GuidOf(path)}, tags [{string.Join(", ", assets.Tags.Get(path))}]");
            if (BuildProfiles.Current is { } profiles)
                Debug.Log($"[Undo] Test profiles: {string.Join(", ", profiles.Entries.Select(e => e.Profile.Name + (e.HasChanges ? "*" : string.Empty)))}, active {profiles.Active.Profile.Name}; bookmarks {ProjectService.Assets?.Bookmarks.Items.Count}; events {string.Join(", ", AudioEventLibrary.Entries.Where(e => e.File is not null).Select(e => e.Id))}");
            if (_watched is not null && UndoDrafts.All.FirstOrDefault(d => d.UndoName == _watched && d.CaptureUndo() is not null) is { } draft)
                Debug.Log($"[Undo] Test draft {_watched}: {System.Text.RegularExpressions.Regex.Replace(draft.CaptureUndo()!, "\\s+", " ")}, unsaved {draft is IToolDriver { HasPendingChanges: true }}");
            Debug.Log($"[Undo] Test: scene mood \"{SceneManager.Active?.Settings.Mood}\", unsaved {SceneManager.Active?.IsDirty}");
            if (SceneUndo.System is not { } undo)
                return;
            List<string> rows = new() { undo.Cursor == 0 ? "> Initial State" : "  Initial State" };
            for (int i = 0; i < undo.Entries.Count; i++)
            {
                UndoEntry entry = undo.Entries[i];
                string mark = i == undo.Cursor - 1 ? ">" : i >= undo.Cursor ? "~" : " ";
                rows.Add($"{mark} {entry.Label} [{entry.Scope.Display}]");
            }
            string actors = string.Join(", ", SceneManager.Scenes.SelectMany(s => s.Members.Keys).Select(id => ActorTree.GetName(new ActorID(id))).OrderBy(n => n, StringComparer.Ordinal));
            string selected = string.Join(", ", Selection.Objects.Select(o => o is ActorID a ? ActorTree.GetName(a) : o.ToString()));
            Debug.Log($"[Undo] Test state cursor {undo.Cursor}/{undo.Entries.Count}: {string.Join(" | ", rows)}");
            Debug.Log($"[Undo] Test scene: actors [{actors}], selection [{selected}]");
            foreach (MaterialDriver material in AssetDrafts.All.OfType<MaterialDriver>())
                Debug.Log($"[Undo] Test draft {material.Path}: {string.Join(", ", material.Draft.Params.Select(p => $"{p.Key}={string.Join(";", p.Value)}"))}, pending {material.HasPendingChanges}");
            string[] watched = (Environment.GetEnvironmentVariable("XG_UI_TEST_UNDO_DUMP") ?? string.Empty).Split('+', StringSplitOptions.RemoveEmptyEntries);
            foreach (EditorScene scene in SceneManager.Scenes)
                foreach (ulong id in scene.Members.Keys)
                    if (watched.Contains(ActorTree.GetName(new ActorID(id))) && ComponentData.TryGet(new ActorID(id), out MeshRendererData data))
                        Debug.Log($"[Undo] Test material {ActorTree.GetName(new ActorID(id))}: {data.Material} submeshes {string.Join(" ", Enumerable.Range(0, Math.Min((int)data.SubmeshCount, MeshRendererData.MaxSubmeshes)).Select(i => data.GetSubmesh(i).Material.ToString()))}");
        }
    }
}
