// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    internal sealed record NameDialogContent(string Title, string Context, string Name, string Extension, Action<Painter, Rect>? DrawPreview,
        Func<string, string?>? Validate, Func<string, string?> Commit, Func<bool>? DrawExtra = null)
    {
        // Replaces the dialog's button label.
        public string? CommitLabel { get; init; }
        // The name an empty field stands for, shown as its hint. It may change while the dialog is open.
        public Func<string>? Suggest { get; init; }
        // Rows over the whole width, under the preview and the name (true = a value changed, which validates again).
        public Func<bool>? DrawBelow { get; init; }
        // Whether Enter and Escape belong to something else, such as an open list.
        public Func<bool>? HoldsKeys { get; init; }
    }

    // The modal behind RenameDialog and CreateDialog: a preview, the context line, a name with a read-only extension,
    // inline errors, then Cancel (Escape) and the commit button (Enter), which is disabled while the name is invalid.
    // validateOnOpen checks the starting name too (a rename starts from a name that is already in use).
    internal sealed class NameDialog
    {
        private const float Width = 400.0f;
        private const float PreviewSize = 48.0f;
        private const float ButtonWidth = 72.0f;

        private readonly string _id;
        private readonly string _commitLabel;
        private readonly bool _validateOnOpen;
        private readonly TextBuffer _text = new(256);
        private Func<NameDialogContent?>? _pending;
        private int _delay;
        private bool _open;
        private NameDialogContent? _content;
        private string? _error;
        private bool _setText;

        public NameDialog(string id, string commitLabel, bool validateOnOpen)
        {
            _id = id;
            _commitLabel = commitLabel;
            _validateOnOpen = validateOnOpen;
        }

        public bool IsOpen => _content is not null;
        public string? Error => _error;

        // Test hooks: types a name, or answers on the next frame.
        public string? HookName { get; set; }
        public bool? HookAnswer { get; set; }

        public void Open(Func<NameDialogContent?> content, int delayFrames)
        {
            _pending = content;
            _delay = Math.Max(delayFrames, 0);
        }

        public void OnGUI()
        {
            if (_pending is not null && (_delay <= 0 || --_delay == 0))
                Begin();
            if (_open)
            {
                _open = false;
                Gui.OpenPopup(_id);
            }
            using var modal = Gui.Modal(_id, _content?.Title ?? _commitLabel, new Vector2(Width, 0.0f));
            if (!modal.IsOpen)
            {
                _content = null;
                return;
            }
            if (_content is not NameDialogContent content)
            {
                Gui.ClosePopup();
                return;
            }
            using (Gui.Horizontal(10.0f))
            {
                using (var preview = Gui.Canvas("##name_preview", new Vector2(PreviewSize, PreviewSize)))
                {
                    Rect rect = Rect.FromXYWH(0.0f, 0.0f, PreviewSize, PreviewSize);
                    preview.Draw.RectFilled(rect, Style.Color(StyleColor.SegmentBg), 4.0f);
                    content.DrawPreview?.Invoke(preview.Draw, Rect.FromXYWH(4.0f, 4.0f, PreviewSize - 8.0f, PreviewSize - 8.0f));
                    preview.Draw.Rect(rect, Style.Color(StyleColor.Border), 4.0f);
                }
                using (Gui.Vertical())
                {
                    DrawName(content);
                    if (content.DrawBelow is null)
                        DrawAnswer(content);
                }
            }
            if (content.DrawBelow is null)
                return;
            if (content.DrawBelow())
                _error = Check(content, _text.Text.Trim());
            DrawAnswer(content);
        }

        private void Begin()
        {
            Func<NameDialogContent?> make = _pending!;
            _pending = null;
            if (make() is not NameDialogContent content)
                return;
            _content = content;
            _text.Text = content.Name;
            _error = _validateOnOpen ? Check(content, content.Name.Trim()) : null;
            _setText = true;
            _open = true;
        }

        private void DrawName(NameDialogContent content)
        {
            if (content.Context.Length > 0)
            {
                using (Gui.Font(FontStyle.Mono))
                    Gui.Label(content.Context);
            }
            if (HookName is string typed)
            {
                HookName = null;
                _text.Text = typed;
                _setText = true;
                _error = Check(content, typed.Trim());
            }
            using (Gui.Horizontal(0.0f))
            {
                if (_setText)
                    Gui.FocusNext();
                TextFieldFlags flags = _setText ? TextFieldFlags.SetText : TextFieldFlags.None;
                _setText = false;
                if ((Gui.TextField("##name", _text, content.Suggest?.Invoke() ?? "Name", 0.0f, flags) & Result.Changed) != 0)
                    _error = Check(content, _text.Text.Trim());
                if (content.Extension.Length > 0)
                    DrawExtension(content.Extension);
            }
            if (content.DrawExtra is not null && content.DrawExtra())
                _error = Check(content, _text.Text.Trim());
            if (_error is not null)
            {
                using var error = Gui.Canvas("##name_error", new Vector2(0.0f, 18.0f));
                error.Draw.Icon(Icon.Warning, new Vector2(7.0f, 9.0f), 12.0f, Style.Color(StyleColor.IconWarning));
                error.Draw.Text(new Vector2(18.0f, 2.0f), Style.Color(StyleColor.IconWarning), _error);
            }
        }

        private void DrawAnswer(NameDialogContent content)
        {
            Gui.Space(4.0f);
            bool keys = content.HoldsKeys?.Invoke() != true;
            bool commit = keys && Gui.KeyPressed(Key.Enter, false);
            bool cancel = keys && Gui.KeyPressed(Key.Escape, false);
            float width = MathF.Max(Gui.AvailableSize.x, ButtonWidth * 2.0f + 4.0f);
            using (var buttons = Gui.Canvas("##name_buttons", new Vector2(width, 22.0f)))
            {
                cancel |= ToggleButton.Draw(buttons.Draw, "##name_cancel", Rect.FromXYWH(width - ButtonWidth * 2.0f - 4.0f, 0.0f, ButtonWidth, 22.0f), Icon.None, null,
                    "Cancel", null, null, false, true, ToggleDot.None).Clicked();
                commit |= ToggleButton.Draw(buttons.Draw, "##name_commit", Rect.FromXYWH(width - ButtonWidth, 0.0f, ButtonWidth, 22.0f), Icon.None, null,
                    content.CommitLabel ?? _commitLabel, null, _error, _error is null, _error is null, ToggleDot.None).Clicked();
            }
            if (HookAnswer is bool answer)
            {
                HookAnswer = null;
                commit |= answer;
                cancel |= !answer;
            }
            if (cancel)
            {
                Close();
                return;
            }
            if (!commit)
                return;
            string name = NameOf(content, _text.Text.Trim());
            _error = Check(content, name);
            if (_error is not null)
                return;
            try
            {
                _error = content.Commit(name);
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
                _error = exception.Message;
            }
            if (_error is null)
                Close();
        }

        private void Close()
        {
            Gui.ClosePopup();
            _content = null;
        }

        private static string NameOf(NameDialogContent content, string typed) => typed.Length == 0 && content.Suggest is not null ? content.Suggest() : typed;

        private static string? Check(NameDialogContent content, string typed) =>
            NameOf(content, typed) is { Length: > 0 } name ? content.Validate?.Invoke(name) : "Enter a name";

        internal static void DrawExtension(string extension)
        {
            float height = MathF.Round(Gui.MeasureText("Ag").y) + 8.0f;
            float width;
            using (Gui.Font(FontStyle.Mono))
                width = MathF.Ceiling(Gui.MeasureText(extension).x) + 16.0f;
            using var canvas = Gui.Canvas("##rename_ext", new Vector2(width, height));
            Rect rect = Rect.FromXYWH(0.0f, 0.0f, width, height);
            canvas.Draw.RectFilled(rect, Style.Color(StyleColor.SegmentBg), 3.0f);
            canvas.Draw.Rect(rect, Style.Color(StyleColor.Border), 3.0f);
            using (Gui.Font(FontStyle.Mono))
            {
                Vector2 size = Gui.MeasureText(extension);
                canvas.Draw.Text(new Vector2(8.0f, MathF.Round((height - size.y) * 0.5f)), Style.Color(StyleColor.TextDim), extension);
            }
            Gui.Tooltip("The extension is fixed");
        }
    }
}
