using xg;
using xg.ui;

namespace SampleGame
{
    // What the ball game's documents tell their Choreo Graphs: Closing and Back come from the document, Message from
    // BallHUD.Say, the others from buttons.
    [Signal]
    public enum BallSignalID
    {
        Closing,
        Back,
        Message,
        Resume,
        Checkpoint,
        Restart,
        Leave,
        Confirmed,
        Cancelled,
        Next,
        Play,
        Levels,
        Level1,
        Level2,
        Quit,
    }

    // The Steps those graphs call. They only ask GameRunner; it changes the level once the menu is closed and time runs.
    public static class BallMenus
    {
        // No ticks before this time: a bigger UI sound has just started.
        private static double _quietUntil;

        [Step("Go to Level", Category = "Ball Game", Note = "0 is the main menu")]
        public static void GoToLevel(StepContext context, int level = 1) => GameRunner.GoTo(level);

        [Step("Next Level", Category = "Ball Game")]
        public static void NextLevel(StepContext context) => GameRunner.GoTo(GameRunner.Level + 1);

        [Step("Restart Level", Category = "Ball Game")]
        public static void RestartLevel(StepContext context) => GameRunner.GoTo(GameRunner.Level);

        [Step("Last Checkpoint", Category = "Ball Game", Note = "Puts the ball back at its last checkpoint")]
        public static void LastCheckpoint(StepContext context) => StickyBall.Current?.GetComponent<RollingBall>()?.Respawn();

        [Step("Pause Sounds", Category = "Ball Game", Note = "Holds the level's Audio Sources, or lets them go on")]
        public static void PauseSounds(StepContext context, bool paused = true)
        {
            ComponentData.All<AudioSourceData>(out ReadOnlySpan<ActorID> sources);
            foreach (ActorID source in sources)
                Audio.SetPaused(Audio.SourcePlay(source), paused);
        }

        [Step("Play UI Sound", Category = "Ball Game", Note = "An audio event, by its Event ID")]
        public static void PlaySound(StepContext context, string sound = "UIOpen")
        {
            _quietUntil = Time.UnscaledElapsed + 0.5;
            Audio.Play(sound);
        }

        // Buttons of a document tick under the pointer or the focus and pop when pressed, until the document closes. The
        // first focus, one right after another UI sound and coming back to the same button at once make no sound.
        [Step("Button Sounds", Category = "Ball Game", Note = "Lets the buttons of the document make sounds")]
        public static void ButtonSounds(StepContext context, SlotRef<UIDocument> document, string move = "UIMove", string click = "UIClick")
        {
            UIElement? last = null;
            bool hadFocus = false;
            double leftAt = double.MaxValue;
            document.Object.View!.Event += (element, type, value) =>
            {
                if (element is not Button)
                    return;
                switch (type)
                {
                    case UIEventType.Click:
                        PlaySound(context, click);
                        break;
                    case UIEventType.HoverStart:
                    case UIEventType.FocusStart:
                        bool first = type == UIEventType.FocusStart && !hadFocus;
                        hadFocus |= type == UIEventType.FocusStart;
                        bool again = element == last && Time.UnscaledElapsed < leftAt + 0.3;
                        if (!again && !first && Time.UnscaledElapsed > _quietUntil)
                            Audio.Play(move);
                        last = element;
                        leftAt = double.MaxValue;
                        break;
                    case UIEventType.HoverEnd:
                        if (element == last)
                            leftAt = Time.UnscaledElapsed;
                        break;
                }
            };
        }

        [Step("Quit Game", Category = "Ball Game")]
        public static void QuitGame(StepContext context) => GameRunner.Quit();
    }
}
