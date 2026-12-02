// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.imui;
using xg.math;
using xg.mcp;

namespace xgMCP.CoreCLR
{
    // The Plan tab: the steps the agent reported with their states, and, while Plan First holds a plan back, Run Plan and
    // Keep Planning.
    internal sealed class PlanView
    {
        private const float ButtonHeight = 22.0f;
        private const float Pad = 8.0f;
        private const float Marker = 18.0f;
        private const float HeaderHeight = 46.0f;

        private static readonly Color32 _green = new(106, 154, 72, 255);
        private static readonly Color32 _grey = new(110, 110, 110, 255);
        private static readonly Color32 _rowBack = new(255, 255, 255, 8);
        private static readonly Color32 _runningBack = new(110, 150, 214, 28);

        private readonly List<RichText> _texts = new();
        private readonly RichText _empty = new();
        private readonly RichText _note = new();
        private string _conversation = string.Empty;
        private int _version = -1;

        public void OnGUI(AgentSession session, Action keepPlanning)
        {
            AgentPlan plan = session.Current.Plan;
            if (_conversation != session.Current.Id || _version != plan.Version)
            {
                _conversation = session.Current.Id;
                _version = plan.Version;
                Sync(plan);
            }
            using ScrollAreaScope area = Gui.ScrollArea("##prompt_plan", default, ScrollAreaFlags.Padded);
            if (!area.IsOpen)
                return;
            if (plan.IsEmpty)
            {
                DrawEmpty(session);
                return;
            }
            DrawHeader(session, plan);
            Gui.Space(6.0f);
            for (int i = 0; i < plan.Steps.Count; i++)
                using (Gui.Id(i))
                {
                    DrawStep(i, plan.Steps[i]);
                    Gui.Space(3.0f);
                }
            Gui.Space(6.0f);
            DrawFooter(session, plan, keepPlanning);
        }

        private void Sync(AgentPlan plan)
        {
            while (_texts.Count < plan.Steps.Count)
                _texts.Add(new RichText());
            for (int i = 0; i < plan.Steps.Count; i++)
                if (_texts[i].Text != plan.Steps[i].Text)
                    _texts[i].Text = plan.Steps[i].Text;
        }

        private void DrawEmpty(AgentSession session)
        {
            using CardScope card = Gui.Card("##prompt_plan_empty", "No Plan Yet", Icon.Cards, null, Style.Color(StyleColor.Icon));
            if (!card.IsOpen)
                return;
            _empty.Text = session.PlanFirst
                ? "Plan First is on. Describe the task in the chat: the agent plans without editing, and its plan shows here for you to run or refine."
                : "Turn on **Plan First** in the chat to have the agent plan before it edits. Plans the agent reports on its own also show here.";
            _empty.OnGUI("##plan_empty_text", out _);
            Gui.Space(4.0f);
            if (!session.PlanFirst && Gui.Button("Turn On Plan First"))
                session.PlanFirst = true;
        }

        private static void DrawHeader(AgentSession session, AgentPlan plan)
        {
            float width = MathF.Max(Gui.AvailableSize.x, 60.0f);
            using CanvasScope canvas = Gui.Canvas("##plan_header", new Vector2(width, HeaderHeight));
            Painter draw = canvas.Draw;
            (string label, Color32 color) = Chip(session, plan);
            float chipWidth = Gui.MeasureText(label).x + 12.0f;
            float textY = 4.0f;
            using (Gui.Font(FontStyle.Bold))
                draw.Text(new Vector2(0.0f, textY), Style.Color(StyleColor.Text), Fit(plan.Title.Length > 0 ? plan.Title : "Plan", width - chipWidth - 8.0f));
            Rect chip = Rect.FromXYWH(width - chipWidth, 2.0f, chipWidth, 20.0f);
            draw.RectFilled(chip, new Color32(color.r, color.g, color.b, 40), 3.0f);
            draw.Text(new Vector2(chip.min.x + 6.0f, textY), color, label);
            string count = $"{plan.DoneCount} of {plan.Steps.Count} done";
            draw.Text(new Vector2(0.0f, 24.0f), Style.Color(StyleColor.TextDim), count);
            float barX = Gui.MeasureText(count).x + 10.0f;
            float barWidth = MathF.Max(width - barX, 0.0f);
            if (barWidth > 20.0f)
            {
                float barY = 24.0f + MathF.Round(Gui.MeasureText("A").y * 0.5f) - 1.0f;
                draw.RectFilled(Rect.FromXYWH(barX, barY, barWidth, 3.0f), new Color32(255, 255, 255, 20), 1.5f);
                float done = barWidth * plan.DoneCount / plan.Steps.Count;
                if (done > 0.0f)
                    draw.RectFilled(Rect.FromXYWH(barX, barY, done, 3.0f), plan.Status == PlanStatus.Finished ? _green : ChatView.PlanBlue, 1.5f);
            }
        }

        private static (string Label, Color32 Color) Chip(AgentSession session, AgentPlan plan) => plan.Status switch
        {
            PlanStatus.Finished => ("Finished", _green),
            PlanStatus.Running => (session.Busy ? "Running" : "In Progress", ChatView.PlanBlue),
            _ when session.Busy => ("Planning", ChatView.PlanBlue),
            _ when session.PlanFirst => ("Waiting for You", ChatView.Amber),
            _ => ("Draft", Style.Color(StyleColor.TextDim)),
        };

        private void DrawStep(int index, PlanStep step)
        {
            RichText text = _texts[index];
            float width = MathF.Max(Gui.AvailableSize.x, 60.0f);
            string number = $"{index + 1}.";
            float numberWidth = Gui.MeasureText("00.").x;
            float textX = Pad + Marker + 6.0f + numberWidth + 4.0f;
            float inner = MathF.Max(width - textX - Pad, 20.0f);
            float lineHeight = Gui.MeasureText("A").y;
            float height = MathF.Max(MathF.Ceiling(text.Measure(inner)), lineHeight) + 12.0f;
            using CanvasScope canvas = Gui.Canvas("##plan_step", new Vector2(width, height));
            Painter draw = canvas.Draw;
            bool running = step.State == PlanStepState.Running;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, height), running ? _runningBack : _rowBack, 3.0f);
            if (running)
                draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, 3.0f, height), ChatView.PlanBlue);
            Vector2 center = new(Pad + Marker * 0.5f, 6.0f + lineHeight * 0.5f);
            DrawMarker(draw, center, step.State);
            draw.Text(new Vector2(Pad + Marker + 6.0f, 6.0f), Style.Color(StyleColor.TextDim), number);
            using (Gui.Region("##plan_step_text", Rect.FromXYWH(textX, 6.0f, inner, height - 12.0f), out _))
                text.OnGUI("##text", out _, inner);
            if (step.State == PlanStepState.Skipped)
                draw.Line(new Vector2(textX, center.y), new Vector2(textX + MathF.Min(Gui.MeasureText(step.Text).x, inner), center.y), _grey);
            Gui.Tooltip(StateLabel(step.State));
        }

        private static void DrawMarker(Painter draw, Vector2 center, PlanStepState state)
        {
            const float r = 7.0f;
            switch (state)
            {
                case PlanStepState.Done:
                    draw.CircleFilled(center, r, _green);
                    Vector2[] check = [new(center.x - 3.5f, center.y), new(center.x - 1.0f, center.y + 2.5f), new(center.x + 3.5f, center.y - 2.5f)];
                    draw.Polyline(check, new Color32(255, 255, 255, 235), false, 1.6f);
                    break;
                case PlanStepState.Running:
                    float pulse = 0.5f + 0.5f * MathF.Sin(Environment.TickCount64 / 180.0f);
                    draw.Circle(center, r, ChatView.PlanBlue, 1.5f);
                    draw.CircleFilled(center, 2.5f + 1.5f * pulse, ChatView.PlanBlue);
                    break;
                case PlanStepState.Skipped:
                    draw.Circle(center, r, _grey, 1.2f);
                    draw.Line(new Vector2(center.x - 3.0f, center.y), new Vector2(center.x + 3.0f, center.y), _grey, 1.5f);
                    break;
                default:
                    draw.Circle(center, r, Style.Color(StyleColor.TextDim), 1.2f);
                    break;
            }
        }

        private void DrawFooter(AgentSession session, AgentPlan plan, Action keepPlanning)
        {
            if (plan.FromText)
            {
                _note.Text = "Taken from the numbered list in the agent's reply, because it didn't report the plan with `plan_update`. Step states won't update.";
                _note.OnGUI("##plan_note", out _);
                Gui.Space(6.0f);
            }
            float width = MathF.Max(Gui.AvailableSize.x, 60.0f);
            bool review = session.PlanFirst && plan.Status == PlanStatus.Draft;
            (string Id, string Label, Icon Icon, string Tooltip, bool Accent, bool Enabled, Action Click)[] buttons = review
                ?
                [
                    ("##plan_run", "Run Plan", Icon.Play, "Turn Plan First off and have the agent carry out these steps; edits follow the Ask or Allow policy",
                        true, session.CanRunPlan, session.RunPlan),
                    ("##plan_keep", "Keep Planning", Icon.Message, "Go back to the chat to refine the plan; edits stay refused", false, !session.Busy, keepPlanning),
                    ("##plan_clear", "Discard", Icon.Trash, "Remove this plan", false, !session.Busy, session.Current.ClearPlan),
                ]
                :
                [
                    ("##plan_clear", "Clear Plan", Icon.Trash, "Remove this plan from the conversation", false, !session.Busy, session.Current.ClearPlan),
                ];
            Rect[] places = new Rect[buttons.Length];
            float x = 0.0f;
            float y = 0.0f;
            for (int i = 0; i < buttons.Length; i++)
            {
                float w = MathF.Min(ToggleButton.Measure(buttons[i].Label, null, false), width);
                if (x > 0.0f && x + w > width)
                {
                    x = 0.0f;
                    y += ButtonHeight + 4.0f;
                }
                places[i] = Rect.FromXYWH(x, y, w, ButtonHeight);
                x += w + 4.0f;
            }
            Action? clicked = null;
            using (CanvasScope canvas = Gui.Canvas("##plan_buttons", new Vector2(width, y + ButtonHeight)))
                for (int i = 0; i < buttons.Length; i++)
                {
                    var b = buttons[i];
                    if (ToggleButton.Draw(canvas.Draw, b.Id, places[i], b.Icon, null, b.Label, null, b.Tooltip, b.Accent, b.Enabled, ToggleDot.None).Clicked())
                        clicked = b.Click;
                }
            clicked?.Invoke();
        }

        private static string StateLabel(PlanStepState state) => state switch
        {
            PlanStepState.Running => "Running",
            PlanStepState.Done => "Done",
            PlanStepState.Skipped => "Skipped",
            _ => "Pending",
        };

        private static string Fit(string text, float width)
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
    }
}
