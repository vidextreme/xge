// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // Hook XG_UI_TEST_UNDO=<step>,<step>,...: one step every 40 frames from frame 300, the state logged 30 frames after
    // each. Steps: select:<actor>, rename:<actor>=<name>, create:<name>, destroy:<actor>, move:<actor>=x;y;z,
    // scenemood:<mood path> (the active scene's mood), undo, redo, run:Undo|Redo (the ribbon commands), jump=<cursor>, clear, open (the History panel).
    internal static class UndoTest
    {
        private const int StartFrame = 300;
        private const int StepFrames = 40;
        private const int LogDelay = 30;

        private static readonly string[]? _steps = Environment.GetEnvironmentVariable("XG_UI_TEST_UNDO") is { Length: > 0 } hook ? hook.Split(',') : null;
        private static int _frame;
        private static HistoryPanel? _focus;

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
                default:
                    Debug.LogWarning($"[Undo] Test: unknown step {step}");
                    break;
            }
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
