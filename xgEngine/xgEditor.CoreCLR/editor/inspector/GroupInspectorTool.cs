// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // One selected Hierarchy group: its name, where it is attached (an actor or the scene root), its members and the
    // group's notes. Notes are Markdown saved in the scene for the editor only; Edit shows a text box, Preview the
    // formatted text. A locked group (or scene) is read-only.
    [InspectorTool("Group", Icon = "Group", Priority = 980, Tooltip = "The selected Hierarchy group and its notes")]
    public sealed class GroupInspectorTool : IInspectorTool
    {
        public ToolUsability OnSelectItems(object[] selection) =>
            selection.Length == 1 && selection[0] is GroupRef ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public void OnInspectorGUI(InspectorToolContext context)
        {
            if (!context.Selection.Items<GroupRef>().Any() || SceneManager.Resolve(context.Selection.Items<GroupRef>().First()) is not { } resolved)
                return;
            (EditorScene scene, SceneGroup group) = resolved;
            GroupViewState view = context.View.State<GroupViewState>();
            using var area = Gui.ScrollArea("##group_content", default, ScrollAreaFlags.Padded);
            if (!area.IsOpen)
                return;
            Vector2 avail = Gui.AvailableSize;
            Gui.Draw.RectFilled(new Rect(new Vector2(-6.0f, -6.0f), new Vector2(avail.x + 6.0f, 100000.0f)), Style.Color(StyleColor.HeaderBg));
            bool locked = SceneManager.IsGroupLocked(scene, group.Id) || scene.Locked;
            ulong owner = scene.OwnerOf(group);
            List<ActorID> members = scene.MembersOf(group.Id, true);
            using (Gui.Horizontal())
            {
                using (Gui.Vertical())
                {
                    using (Gui.Font(FontStyle.Bold))
                        Gui.Label(group.Name);
                    Gui.Label(owner != 0 ? $"Attached to {ActorTree.GetName(new ActorID(owner))} in {scene.Name}" : $"At the root of {scene.Name}");
                }
                Gui.FlexibleSpace();
                if (locked)
                    Gui.Label("locked");
                context.DrawLock();
            }
            Gui.Space(4.0f);
            using (var card = Gui.Card("##members", $"Members ({members.Count})", Icon.Group, null, Style.Color(StyleColor.Icon)))
            {
                if (card.IsOpen)
                {
                    Gui.Label(members.Count == 0 ? "No actors yet." : string.Join(", ", members.Take(12).Select(ActorTree.GetName)) + (members.Count > 12 ? $" and {members.Count - 12} more" : string.Empty));
                    Gui.Label("The transform tools move them together.");
                }
            }
            Gui.Space(2.0f);
            DrawNote(scene, group, view, locked);
            NoteHook(scene, group);
        }

        private static void DrawNote(EditorScene scene, SceneGroup group, GroupViewState view, bool locked)
        {
            using var card = Gui.Card("##note", "Notes", Icon.Message, null, Style.Color(group.Note.Length > 0 ? StyleColor.Accent : StyleColor.Icon));
            if (!card.IsOpen)
                return;
            if (view.GroupId != group.Id)
            {
                view.GroupId = group.Id;
                view.Editing = false;
            }
            if (_hookEdit && !locked)
            {
                _hookEdit = false;
                BeginEdit(view, group);
            }
            using (Gui.Horizontal(4.0f))
            {
                Gui.Label(view.Editing ? "Editing" : "Preview");
                Gui.FlexibleSpace();
                if (view.Editing)
                {
                    if (Gui.Button("Preview"))
                        view.Editing = false;
                }
                else
                    using (Gui.Disabled(locked))
                        if (Gui.Button("Edit") && !locked)
                            BeginEdit(view, group);
            }
            Gui.Space(2.0f);
            if (view.Editing && !locked)
            {
                Result result = Gui.TextBox("##note_text", view.Buffer, "Notes for this group (Markdown: **bold**, `code`, # headings, - lists)", new Vector2(0.0f, -320.0f));
                if ((result & Result.Changed) != 0)
                    SceneManager.SetGroupNote(scene, group, view.Buffer.Text);
                return;
            }
            if (group.Note.Length == 0)
            {
                Gui.Label(locked ? "No notes." : "No notes. Edit adds some; they're saved in the scene for the editor only.");
                return;
            }
            view.Text.Text = group.Note;
            view.Text.OnGUI("##note_preview", out _);
        }

        private static void BeginEdit(GroupViewState view, SceneGroup group)
        {
            view.Editing = true;
            view.Buffer.Text = group.Note;
        }

        // Hook: XG_UI_TEST_GROUP_NOTE=preview|edit (logs the shown group 30 draws after it shows; edit opens the text box).
        private static string? _hookMode = Environment.GetEnvironmentVariable("XG_UI_TEST_GROUP_NOTE");
        private static int _hookFrames;
        private static bool _hookEdit;

        private static void NoteHook(EditorScene scene, SceneGroup group)
        {
            if (_hookMode is null || ++_hookFrames != 30)
                return;
            if (_hookMode == "edit")
                _hookEdit = true;
            Debug.Log($"[Debug] Group inspector {group.Name}: {scene.MembersOf(group.Id, true).Count} member(s), note {group.Note.Length} char(s)");
        }
    }

    public sealed class GroupViewState
    {
        public string? GroupId;
        public bool Editing;
        public TextBuffer Buffer { get; } = new(8192);
        public RichText Text { get; } = new();
    }
}
