using System.Diagnostics;
using xg;
using xg.ui;
using Debug = xg.Debug;

namespace SampleGame
{
    // What the title screen (UI/Mainmenu.xui) asks about the game.
    [ComponentIcon("Home", Color = "#E8503F")]
    [ComponentDescription("Values and conditions for the main menu.")]
    [RequireComponent(typeof(UIDocument))]
    public sealed class MainMenu : Component
    {
        public string Level1Name => GameRunner.LevelName(1);
        public string Level2Name => GameRunner.LevelName(2);
        public bool HasLevel2 => GameRunner.LevelCount > 1;
        public string EngineLink => "github.com/vidextreme/xge";

        // Opens the engine's page in the player's browser.
        public void OpenEngineLink()
        {
            try
            {
                Process.Start(new ProcessStartInfo($"https://{EngineLink}") { UseShellExecute = true })?.Dispose();
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[Project] Can't open {EngineLink}: {e.Message}");
            }
        }

        [Condition("Came from a Level", Category = "Ball Game", Tooltip = "Whether the player was in a level before, so the title can be skipped")]
        public static bool CameFromLevel(StepContext context) => GameRunner.CameFromLevel;
    }
}
