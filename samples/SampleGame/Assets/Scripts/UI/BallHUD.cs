using xg;
using xg.ui;

namespace SampleGame
{
    // What the ball game's UI Documents show (UI/Ball). Their bindings read the properties here once a frame, and the game
    // calls Say for the line in the middle. It sits in Scenes/BallUI, which GameRunner opens next to every level, so a
    // level needs no UI of its own.
    [ComponentIcon("UIDocument", Color = "#8A4FD0")]
    [ComponentDescription("Values for the ball game's UI: size, next gate, clock, messages and results.")]
    [RequireComponent(typeof(UIDocument))]
    public sealed class BallHUD : Component, IComponentUpdate<BallHUD>
    {
        [Tooltip("The UI Document that opens when the level is done")]
        public ComponentRef<UIDocument> Results = new();

        [NotchTags("s")]
        [Tooltip("How long after the goal the results open")]
        public float ResultsDelay = 1.2f;

        private static BallHUD? _current;

        private SizeGate? _gate;
        private float _time;
        private float _resultsIn;
        private bool _finished;
        private int _level = 1;

        public static BallHUD? Current => _current is { IsAttached: true } hud ? hud : null;

        public string Size { get; private set; } = "1.00 m";
        public string Things { get; private set; } = "0 things";
        public int Count { get; private set; }
        public float Share { get; private set; }
        public bool IsBigEnough { get; private set; }
        public string Next { get; private set; } = "Next gate";
        public string Needed { get; private set; } = string.Empty;
        public string Clock { get; private set; } = "0:00";
        public string Level { get; private set; } = "Level 1";
        public string LevelTitle { get; private set; } = "Level 1";
        public string Message { get; private set; } = string.Empty;
        public string GateLabel { get; private set; } = string.Empty;
        public bool ShowsGate { get; private set; }
        public bool HasNextLevel { get; private set; }
        public bool IsLastLevel => !HasNextLevel;

        public static void OnUpdate(BallHUD self, float deltaTime) => self.Tick(deltaTime);

        // Shows a line in the middle of the screen for a moment.
        public static void Say(string text)
        {
            if (Current is not { } hud)
                return;
            hud.Message = text;
            hud.GetComponent<UIDocument>()?.SendSignal(BallSignalID.Message);
        }

        // Stops the clock and opens the results.
        public void Finish(bool hasNext)
        {
            HasNextLevel = hasNext;
            _finished = true;
            _resultsIn = ResultsDelay;
        }

        private void Tick(float deltaTime)
        {
            _current = this;
            if (StickyBall.Current is { } ball && !_finished)
            {
                _time += deltaTime;
                ReadBall(ball);
            }
            if (Goal.Current is { } goal && goal.Level != _level)
                _level = goal.Level;
            Level = $"Level {_level}";
            LevelTitle = $"Level {_level}: {GameRunner.LevelName(_level)}";
            Clock = $"{(int)_time / 60}:{(int)_time % 60:00}";
            if (_resultsIn > 0.0f && (_resultsIn -= deltaTime) <= 0.0f)
                Results.Value?.Open();
        }

        private void ReadBall(StickyBall ball)
        {
            float size = ball.Diameter;
            Size = $"{size:0.00} m";
            Count = ball.Count;
            Things = ball.Count == 1 ? "1 thing" : $"{ball.Count} things";
            SizeGate? gate = SizeGate.Next();
            if (gate != _gate)
            {
                _gate = gate;
                GetComponent<UIDocument>()?.SetSlot("Gate", gate?.Actor);
            }
            ShowsGate = gate is not null;
            bool fits = gate is null || size >= gate.Needed;
            if (fits && !IsBigEnough && gate is not null)
                Audio.Play("UIReady");
            IsBigEnough = fits;
            Share = gate is null ? 1.0f : Math.Clamp(size / gate.Needed, 0.0f, 1.0f);
            Next = gate is null ? "To the goal" : IsBigEnough ? "Big enough" : "Next gate";
            Needed = gate is null ? string.Empty : $"{gate.Needed:0.00} m";
            GateLabel = IsBigEnough ? "Open" : Needed;
        }

        protected override void OnAttached() => _current = this;

        protected override void OnDetached()
        {
            if (_current == this)
                _current = null;
        }
    }
}
