// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // How the game is shown while it plays in the editor.
    public enum GameViewMode
    {
        // In the Game panel where it is.
        Normal,
        // The Game panel fills the dock area; the toolbar with the play buttons stays.
        Expanded,
        // The game covers the whole screen, without the editor.
        Fullscreen,
    }

    // Shows the Game view big while playing (the menu beside Play) and puts the panels back on Stop. The picture grows from
    // the Game panel and shrinks back into it, drawn over the editor, while the view renders at its final size from the
    // start. Shift+F11 switches between the big view and the editor during a run.
    public static class GameView
    {
        private const float GrowSeconds = 0.18f;
        private const int PrepareFrames = 20;
        private const int WindowFrames = 30;

        private enum Phase
        {
            Docked,
            // The Game panel's tab comes to the front and the view gets its final size.
            Preparing,
            Growing,
            Shown,
            // The main window leaves the screen's fullscreen.
            Leaving,
            Shrinking,
        }

        private static Phase _phase;
        private static GameViewMode _big;
        private static GamePanel? _panel;
        private static GameViewMode? _enter;
        private static bool _leave;
        private static bool _restore;
        private static bool _recorded;
        private static bool _opened;
        private static Panel? _tabBefore;
        private static int _frames;
        private static float _progress;
        private static Rect _from;
        private static Rect _now;
        private static Rect _docked;

        // The picked view, remembered in the layout with the Game panel.
        public static GameViewMode Mode { get; set; }

        public static bool IsBig => _phase is Phase.Preparing or Phase.Growing or Phase.Shown;

        // The main window's state from before the game covered the screen, while it does.
        public static MainWindow.State? WindowBefore { get; private set; }

        internal static void OnPlay()
        {
            if (_restore)
                RestorePanels();
            _recorded = false;
            _enter = Mode == GameViewMode.Normal ? null : Mode;
        }

        internal static void OnStop()
        {
            _enter = null;
            _leave = true;
            _restore = true;
        }

        // Shift+F11 on panel; false when it isn't about the running game.
        internal static bool Toggle(Panel? panel)
        {
            if (!PlayMode.IsActive)
                return false;
            if (IsBig)
            {
                _leave = true;
                return true;
            }
            if (panel is not GamePanel || panel.IsFullscreen)
                return false;
            _enter = Mode == GameViewMode.Normal ? GameViewMode.Expanded : Mode;
            return true;
        }

        // Every frame in the toolbar's GUI, before the panels are laid out.
        internal static void OnGUI()
        {
            if (_leave)
            {
                _leave = false;
                if (IsBig)
                    Leave();
            }
            else if (_enter is { } mode)
            {
                _enter = null;
                if (!IsBig)
                    Enter(mode);
            }
            if (_phase == Phase.Docked)
            {
                if (_restore)
                    RestorePanels();
                return;
            }
            if (_panel is not { IsRegistered: true } panel)
            {
                Release();
                return;
            }
            panel.TryGetPlace(out PanelPlace place);
            _frames++;
            switch (_phase)
            {
                case Phase.Preparing: Prepare(panel, place); break;
                case Phase.Growing: Grow(panel, place); break;
                case Phase.Shown: Keep(panel, place); break;
                case Phase.Leaving: LeaveScreen(panel, place); break;
                case Phase.Shrinking: Shrink(panel, place); break;
            }
        }

        private static void Enter(GameViewMode mode)
        {
            GamePanel? existing = ImUI.RegisteredPanels.OfType<GamePanel>().FirstOrDefault();
            bool wasOpen = existing is { IsOpen: true };
            _panel = Panel.Open<GamePanel>();
            if (!_recorded)
            {
                _recorded = true;
                _opened = !wasOpen;
                _tabBefore = wasOpen && _panel.TryGetPlace(out PanelPlace place) ? place.Shown : null;
            }
            if (mode == GameViewMode.Expanded && _panel.IsFullscreen)
                return;
            _big = mode;
            _panel.Focus();
            _frames = 0;
            _phase = Phase.Preparing;
        }

        private static void Prepare(GamePanel panel, PanelPlace place)
        {
            if (_frames < 2)
                return;
            if (!UIAnimation.Enabled || !place.Docked || !panel.FillsPanel || _frames > PrepareFrames)
            {
                Show(panel);
                return;
            }
            _from = _docked = place.Content;
            Rect to = Target(place);
            Vector2 size = _big == GameViewMode.Fullscreen ? ScreenSize() ?? to.Size : to.Size;
            panel.FixedSize = new Vector2(MathF.Floor(size.x), MathF.Floor(size.y));
            if (panel.ViewId == 0 || panel.ViewSize != panel.FixedSize)
                return;
            _progress = 0.0f;
            _phase = Phase.Growing;
            Grow(panel, place);
        }

        private static void Grow(GamePanel panel, PanelPlace place)
        {
            _progress = UIAnimation.Step(_progress, true, GrowSeconds, PlayMode.FrameSeconds);
            Draw(panel, Mix(_from, Target(place), UIAnimation.EaseOut(_progress)));
            if (_progress >= 1.0f)
                Show(panel);
        }

        private static void Show(GamePanel panel)
        {
            _phase = Phase.Shown;
            _frames = 0;
            if (_big == GameViewMode.Expanded)
            {
                panel.SetFullscreen(true);
            }
            else
            {
                panel.Covered = true;
                Panel.Open<GameCover>().Focus();
                if (MainWindow.TryGet(out MainWindow.State window))
                {
                    WindowBefore = window;
                    MainWindow.SetFullscreen(true);
                }
            }
            Debug.Log($"[Play] Game view {_big}");
        }

        private static void Keep(GamePanel panel, PanelPlace place)
        {
            if (_big == GameViewMode.Expanded)
            {
                if (_frames >= 2)
                    panel.FixedSize = null;
                if (_frames < 4 && !panel.IsFullscreen)
                    panel.SetFullscreen(true);
                else if (!panel.IsFullscreen)
                    _phase = Phase.Docked;
                return;
            }
            if (panel.FixedSize is { } size && (_frames > WindowFrames || (MathF.Floor(place.Viewport.x) == size.x && MathF.Floor(place.Viewport.y) == size.y)))
                panel.FixedSize = null;
        }

        private static void Leave()
        {
            if (_panel is not { } panel)
                return;
            panel.TryGetPlace(out PanelPlace place);
            Rect big = Target(place);
            bool shown = _phase == Phase.Shown;
            _from = _phase == Phase.Growing ? _now : big;
            bool grown = _phase != Phase.Preparing;
            panel.FixedSize = null;
            if (shown && _big == GameViewMode.Fullscreen)
            {
                panel.Covered = false;
                ImUI.RegisteredPanels.OfType<GameCover>().FirstOrDefault()?.Close();
                if (WindowBefore is { Fullscreen: false })
                    MainWindow.SetFullscreen(false);
                _phase = Phase.Leaving;
            }
            else
            {
                if (panel.IsFullscreen)
                    panel.SetFullscreen(false);
                _phase = grown ? Phase.Shrinking : Phase.Docked;
            }
            panel.Focus();
            _frames = 0;
            _progress = 0.0f;
            Debug.Log("[Play] Game view back in its panel");
        }

        private static void LeaveScreen(GamePanel panel, PanelPlace place)
        {
            _from = new Rect(new Vector2(0.0f, 0.0f), place.Viewport);
            if (UIAnimation.Enabled && place.Docked)
                Draw(panel, _from);
            bool back = !MainWindow.TryGet(out MainWindow.State window) || !window.Fullscreen || WindowBefore is { Fullscreen: true };
            if (_frames < 4 || (!back && _frames < WindowFrames))
                return;
            WindowBefore = null;
            _phase = Phase.Shrinking;
        }

        private static void Shrink(GamePanel panel, PanelPlace place)
        {
            _progress = UIAnimation.Step(_progress, true, GrowSeconds, PlayMode.FrameSeconds);
            Rect to = place.Docked ? place.Content : _docked;
            if (_progress >= 1.0f || to.Width < 1.0f || !panel.FillsPanel)
                _phase = Phase.Docked;
            else
                Draw(panel, Mix(_from, to, UIAnimation.EaseOut(_progress)));
        }

        private static void RestorePanels()
        {
            _restore = false;
            if (!_recorded)
                return;
            _recorded = false;
            if (_opened)
                _panel?.Close();
            else if (_tabBefore is { IsRegistered: true, IsOpen: true } tab && tab != _panel)
                tab.Focus();
            _tabBefore = null;
        }

        // The Game panel went away while it was big.
        private static void Release()
        {
            ImUI.RegisteredPanels.OfType<GameCover>().FirstOrDefault()?.Close();
            if (WindowBefore is { Fullscreen: false })
                MainWindow.SetFullscreen(false);
            WindowBefore = null;
            _panel = null;
            _phase = Phase.Docked;
        }

        private static Rect Target(PanelPlace place) =>
            _big == GameViewMode.Fullscreen ? new Rect(new Vector2(0.0f, 0.0f), place.Viewport) : place.Fullscreen;

        // The size of the display the main window is on.
        private static Vector2? ScreenSize()
        {
            if (!MainWindow.TryGet(out MainWindow.State window))
                return null;
            int x = window.X + window.Width / 2;
            int y = window.Y + window.Height / 2;
            foreach (MainWindow.Display display in MainWindow.Displays)
                if (x >= display.X && y >= display.Y && x < display.X + display.Width && y < display.Y + display.Height)
                    return new Vector2(display.Width, display.Height);
            return null;
        }

        private static Rect Mix(Rect from, Rect to, float t) => new(Vector2.Lerp(from.min, to.min, t), Vector2.Lerp(from.max, to.max, t));

        // The view's picture over the editor, cut to the shape of rect.
        private static void Draw(GamePanel panel, Rect rect)
        {
            _now = rect;
            Vector2 size = panel.ViewSize;
            if (panel.ViewId == 0 || size.x < 1.0f || size.y < 1.0f || rect.Width < 1.0f || rect.Height < 1.0f)
                return;
            float picture = size.x / size.y;
            float shape = rect.Width / rect.Height;
            float cutX = shape < picture ? (1.0f - shape / picture) * 0.5f : 0.0f;
            float cutY = shape > picture ? (1.0f - picture / shape) * 0.5f : 0.0f;
            ImUI.DrawOverlay(panel.ViewId, rect, new Vector2(cutX, cutY), new Vector2(1.0f - cutX, 1.0f - cutY), Style.Color(StyleColor.Border));
        }
    }

    // The Game view over the whole main window while it plays in Fullscreen, with the keys that lead back for a moment.
    internal sealed class GameCover : Panel
    {
        private const float HintSeconds = 4.0f;
        private const float HintFadeSeconds = 0.3f;

        private float _hintTime;
        private float _hint;

        public override string Title => "Game Fullscreen";
        public override PanelFlags Flags => PanelFlags.FillViewport | PanelFlags.Cover | PanelFlags.NoPadding | PanelFlags.NoScrollbar;

        protected override void OnEnable()
        {
            _hintTime = 0.0f;
            _hint = 1.0f;
        }

        protected override void OnGUI()
        {
            ImUI.RegisteredPanels.OfType<GamePanel>().FirstOrDefault()?.DrawInCover();
            DrawHint();
        }

        private void DrawHint()
        {
            bool paused = PlayMode.State == PlayState.Paused;
            _hintTime = paused ? 0.0f : _hintTime + PlayMode.FrameSeconds;
            _hint = UIAnimation.Step(_hint, _hintTime < HintSeconds, HintFadeSeconds, PlayMode.FrameSeconds);
            if (_hint <= 0.0f)
                return;
            (string Id, string Text)[] keys =
            [
                (PlayCommands.StopId, "stop"),
                (PlayCommands.PlayPauseId, paused ? "resume" : "pause"),
                (PanelCommands.FullscreenId, "back to the editor"),
            ];
            const float gap = 24.0f;
            List<(string Key, string Text)> shown = keys.Select(k => (ContextMenu.ShortcutOf(k.Id) ?? string.Empty, " " + k.Text)).Where(k => k.Item1.Length > 0).ToList();
            if (shown.Count == 0)
                return;
            Vector2 line = Gui.MeasureText("A");
            float width = shown.Sum(k => Gui.MeasureText(k.Key).x + Gui.MeasureText(k.Text).x) + gap * (shown.Count - 1);
            Painter draw = Gui.Draw;
            Rect box = Rect.FromXYWH(MathF.Round((ScreenWidth() - width) * 0.5f) - 14.0f, 18.0f, width + 28.0f, line.y + 14.0f);
            draw.RectFilled(box, Faded(new Color32(17, 17, 17, 221)), 3.0f);
            float x = box.min.x + 14.0f;
            foreach ((string key, string text) in shown)
            {
                draw.Text(new Vector2(x, box.min.y + 7.0f), Faded(new Color32(156, 192, 245, 255)), key);
                x += Gui.MeasureText(key).x;
                draw.Text(new Vector2(x, box.min.y + 7.0f), Faded(new Color32(224, 224, 224, 255)), text);
                x += Gui.MeasureText(text).x + gap;
            }
        }

        private Color32 Faded(Color32 color)
        {
            color.a = (byte)(color.a * _hint);
            return color;
        }

        private float ScreenWidth() => TryGetPlace(out PanelPlace place) ? place.Viewport.x : Gui.AvailableSize.x;
    }
}
