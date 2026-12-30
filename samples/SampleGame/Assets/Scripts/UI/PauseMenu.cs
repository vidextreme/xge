using xg;
using xg.ui;

namespace SampleGame
{
    // The controls the pause menu listens to, see Controls/Menu.xck. A control sends the menu's Choreo Graph the signal
    // that has its name.
    [Controls]
    public enum MenuControlID
    {
        [Bind("Keyboard/Escape", "Keyboard/P", "Gamepad/Start", "Gamepad/East")] Back,
    }

    // What the pause menu's buttons and controls tell its Choreo Graph (Choreo/PauseMenu.xgg).
    [Signal]
    public enum MenuSignalID
    {
        Closing,
        Back,
        Resume,
        Quit,
        Confirmed,
        Cancelled,
    }

    // Opens the UI Document of its actor when the game should pause. Everything after that, from the slide in to the
    // question before quitting, is in the document's Choreo Graph.
    [ComponentIcon("Pause")]
    [ComponentDescription("Opens the pause menu with Esc, P or Start.")]
    [RequireComponent(typeof(UIDocument))]
    public sealed class PauseMenu : Component, IComponentUpdate<PauseMenu>
    {
        [AssetType("controls")]
        [Tooltip("A control profile made for MenuControlID")]
        public AssetReference Controls;

        private ControlProfile<MenuControlID>? _controls;

        public static void OnUpdate(PauseMenu component, float deltaTime) => component.Tick();

        private void Tick()
        {
            if (_controls is null)
            {
                _controls = ControlProfile<MenuControlID>.Load(Controls);
                _controls.Push(ControlMode.Shared);
            }
            if (_controls.Pressed(MenuControlID.Back) && Actor!.GetComponent<UIDocument>() is { IsOpen: false } menu)
                menu.Open();
        }

        protected override void OnDetached()
        {
            _controls?.Pop();
            Time.Scale = 1.0f;
        }

        // Time.Scale 0 stands the game still. The menu's graph runs on Unscaled time, so it goes on.
        [Step("Set Time Scale", Category = "Sample", Note = "Pauses or resumes the game")]
        public static void SetTimeScale(StepContext context, [Range(0.0f, 2.0f)] float scale = 1.0f) => Time.Scale = scale;

        [Step("Log", Category = "Sample")]
        public static void Log(StepContext context, string text = "") => Debug.Log($"[Project] {text}");
    }
}
