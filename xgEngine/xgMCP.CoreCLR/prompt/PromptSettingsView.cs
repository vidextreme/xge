// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.imui;
using xg.math;
using xg.mcp;

namespace xgMCP.CoreCLR
{
    // The settings tab: the agent program, its arguments and how long conversations are kept. Edits stay a draft until
    // Save.
    internal sealed class PromptSettingsView
    {
        private const string Help =
            "The program is started in the project folder and talks over stdin and stdout, one JSON object per line. " +
            "It signs in with its own account; the panel stores no credentials.\n" +
            "Placeholders: `{mcpConfig}` (a file with this editor's address and a token that lasts while the program runs), " +
            "`{session}` (the conversation to resume) and `{project}`. " +
            "The planning arguments are added while Plan First is on; the editor refuses edits then either way.";

        private readonly TextBuffer _program = new(1024);
        private readonly TextBuffer _arguments = new(4096);
        private readonly TextBuffer _resume = new(1024);
        private readonly TextBuffer _plan = new(1024);
        private readonly RichText _help = new(Help);
        private PromptSettings? _draft;
        private PromptSettings? _base;
        private volatile string? _chosen;
        private bool _setText;

        public void OnGUI(AgentSession session)
        {
            if (_base is null || !ReferenceEquals(_base, session.Settings))
                Reset(session.Settings);
            PromptSettings draft = _draft!;
            if (_chosen is string chosen)
            {
                _chosen = null;
                _program.Text = chosen;
                _setText = true;
            }
            TextFieldFlags flags = _setText ? TextFieldFlags.SetText : TextFieldFlags.None;
            _setText = false;

            using ScrollAreaScope area = Gui.ScrollArea("##prompt_settings", default, ScrollAreaFlags.Padded);
            if (!area.IsOpen)
                return;
            using (CardScope card = Gui.Card("##prompt_program", "Agent Program", Icon.Code, null, Style.Color(StyleColor.Icon)))
            {
                if (card.IsOpen)
                {
                    Gui.Label("Program");
                    using (Gui.Horizontal(4.0f))
                    {
                        Gui.TextField("##prompt_program_path", _program, "Path or name of the program", 0.0f, flags);
                        if (Gui.Button("Browse..."))
                            FileDialog.OpenFile(path => _chosen = path, "Programs", "exe;cmd;bat");
                    }
                    Gui.Space(4.0f);
                    Gui.Label("Arguments");
                    Gui.TextBox("##prompt_arguments", _arguments, null, new Vector2(0.0f, -90.0f), flags);
                    Gui.Space(4.0f);
                    Gui.Label("Arguments to Resume a Conversation");
                    Gui.TextField("##prompt_resume", _resume, null, 0.0f, flags);
                    Gui.Space(4.0f);
                    Gui.Label("Arguments for Plan First");
                    Gui.TextField("##prompt_plan", _plan, "None: the editor's refusal alone keeps the agent from editing", 0.0f, flags);
                    Gui.Space(6.0f);
                    _help.OnGUI("##prompt_settings_help", out _);
                }
            }
            Gui.Space(6.0f);
            using (CardScope card = Gui.Card("##prompt_history", "Conversations", Icon.Clock, null, Style.Color(StyleColor.Icon)))
            {
                if (card.IsOpen)
                {
                    int days = draft.KeepDays;
                    if (Gui.Field("Keep for (Days)", ref days))
                        draft.KeepDays = Math.Clamp(days, 0, 3650);
                    Gui.Tooltip("Conversations not changed for this many days are deleted when the editor starts; 0 keeps them");
                }
            }
            draft.Program = _program.Text;
            draft.Arguments = _arguments.Text;
            draft.ResumeArguments = _resume.Text;
            draft.PlanArguments = _plan.Text;
            bool changed = !draft.SameAs(session.Settings);
            Gui.Space(6.0f);
            using (Gui.Horizontal(4.0f))
            {
                using (Gui.Disabled(!changed))
                {
                    if (Gui.Button("Save"))
                        session.ApplySettings(draft);
                    if (Gui.Button("Revert"))
                        Reset(session.Settings);
                }
                Gui.FlexibleSpace();
                if (Gui.Button("Default Arguments"))
                {
                    _arguments.Text = AgentCommandLine.DefaultArguments;
                    _resume.Text = AgentCommandLine.DefaultResumeArguments;
                    _plan.Text = AgentCommandLine.DefaultPlanArguments;
                    _setText = true;
                }
                Gui.Tooltip("Put the default arguments back into the draft");
            }
            if (!session.SettingsReadable)
                Gui.Label("settings.json can't be read, so Save is refused until it's fixed or deleted.");
        }

        private void Reset(PromptSettings settings)
        {
            _base = settings;
            _draft = settings.Clone();
            _program.Text = settings.Program;
            _arguments.Text = settings.Arguments;
            _resume.Text = settings.ResumeArguments;
            _plan.Text = settings.PlanArguments;
            _setText = true;
        }
    }
}
