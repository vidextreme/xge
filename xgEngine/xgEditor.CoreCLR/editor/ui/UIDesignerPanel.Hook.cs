// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;
using xg.ui;

namespace xgEditor.CoreCLR
{
    // XG_UI_TEST_UI=<step>,... runs one step every 30 frames from frame 200: open:<path>, theme:<path>[=<style>], select:<name>,
    // add:<type>, state:<state>, left:<tab>, right:<tab>, slot:<name>=<actor>, drag:<x>;<y>, resize:<x>;<y>, menu, preview, safe,
    // fit, resolution:<n>, backdrop:<n>, undo, redo, save, revert, graph (switches the tab), g:<step of XG_UI_TEST_CHOREO>, styleleft:<tab>, styleright:<tab>.
    public sealed partial class UIDesignerPanel
    {
        private static readonly string? _hook = Environment.GetEnvironmentVariable("XG_UI_TEST_UI");
        private static int _hookFrame;
        private (string Step, string Value)? _hookStep;

        public static void UpdateHook()
        {
            if (string.IsNullOrEmpty(_hook) || ++_hookFrame < 200 || (_hookFrame - 200) % 30 != 0)
                return;
            string[] steps = _hook.Split(',', StringSplitOptions.RemoveEmptyEntries);
            int at = (_hookFrame - 200) / 30;
            if (at >= steps.Length)
                return;
            string[] parts = steps[at].Split(':', 2);
            string value = parts.Length > 1 ? parts[1] : string.Empty;
            string[] pair = value.Split('=', 2);
            if (parts[0] == "open")
                Open(value);
            else if (parts[0] == "theme")
                UIThemeEditorPanel.Open(pair[0], pair.Length > 1 ? pair[1] : string.Empty);
            else if (parts[0] is "styleleft" or "styleright" or "stylestate")
                ImUI.RegisteredPanels.OfType<UIThemeEditorPanel>().FirstOrDefault()?.RunStep(parts[0], value);
            else if (ImUI.RegisteredPanels.OfType<UIDesignerPanel>().FirstOrDefault() is { Driver: not null } panel)
                panel._hookStep = (parts[0], value);
            Debug.Log($"[UI] Hook {steps[at]}");
        }

        private static ActorID? ActorNamed(string name)
        {
            List<ActorID> left = new();
            ActorTree.GetRoots(left);
            for (int i = 0; i < left.Count; i++)
            {
                if (ActorTree.GetName(left[i]) == name)
                    return left[i];
                List<ActorID> children = new();
                ActorTree.GetChildren(left[i], children);
                left.AddRange(children);
            }
            return null;
        }

        private void RunHookStep()
        {
            if (_hookStep is not { } step)
                return;
            _hookStep = null;
            RunStep(step.Step, step.Value);
        }

        private void RunStep(string step, string value)
        {
            string[] pair = value.Split('=', 2);
            switch (step)
            {
                case "select" when Document.FindByIdOrName(value) is { } element:
                    Select(element);
                    break;
                case "add" when UICatalog.TryType(value, out UIElementType type):
                    AddElement(type);
                    break;
                case "state":
                    _state = value;
                    break;
                case "left":
                    _leftTab = int.Parse(value);
                    break;
                case "right":
                    _rightTab = int.Parse(value);
                    break;
                case "slot" when Document.Slot(pair[0]) is { } slot && ActorNamed(pair[1]) is { } actor:
                    _previewed[slot.Id] = actor;
                    _shownVersion = -1;
                    break;
                case "drag" or "resize":
                {
                    float[] by = value.Split(';').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                    (_handleX, _handleY) = (1, 1);
                    BeginDrag(step == "drag" ? DragKind.Move : DragKind.Resize);
                    if (_drag != DragKind.None)
                        MoveEdges(new Vector2(by[0], by[1]));
                    EndDrag();
                    break;
                }
                case "graph":
                    ShowGraph(!_showGraph);
                    break;
                case "g":
                    _graph.RunStep(value.Split(':')[0], value.Contains(':') ? value[(value.IndexOf(':') + 1)..] : string.Empty);
                    break;
                case "menu":
                    OpenElementMenu();
                    break;
                case "preview":
                    SetPreview(!_preview);
                    break;
                case "safe":
                    _safeArea = !_safeArea;
                    break;
                case "fit":
                    _fit = true;
                    break;
                case "resolution":
                    (_resolution, _fit) = (int.Parse(value), true);
                    break;
                case "backdrop":
                    _backdrop = int.Parse(value);
                    break;
                case "undo":
                    ChoreoUndoSource.Current?.Undo();
                    break;
                case "redo":
                    ChoreoUndoSource.Current?.Redo();
                    break;
                case "save":
                    Driver!.Apply();
                    break;
                case "revert":
                    Driver!.Revert();
                    break;
            }
        }
    }

    public sealed unsafe partial class UIThemeEditorPanel
    {
        internal void RunStep(string step, string value)
        {
            if (step == "styleleft")
                _leftTab = int.Parse(value);
            else if (step == "styleright")
                _rightTab = int.Parse(value);
            else
                _state = value;
        }
    }
}
