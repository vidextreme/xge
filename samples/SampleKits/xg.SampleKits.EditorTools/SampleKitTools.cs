using xg;
using xg.editor;

[assembly: ToolCategory("Sample Kits", Icon = "Puzzle", Priority = 510, Tooltip = "Tools from the sample kits in samples/SampleKits")]
[assembly: ToolGroup("Sample Kits", "Editor Kit", Tooltip = "Buttons from the xg.SampleKits.EditorTools kit")]

namespace xg.SampleKits.EditorTools
{
    // Editor kit example. The kit's .xam (Editor platform) builds this folder into xg.SampleKits.EditorTools.dll, which
    // the editor loads like a project's Editor scripts, so its [ToolButton]s join the ribbon: Tools > Sample Kits >
    // Editor Kit > Count Selected. Select a few actors or assets first; the button stays disabled with nothing selected.
    public static class SampleKitTools
    {
        [ToolButton("Count Selected", Category = "Sample Kits", Group = "Editor Kit", Icon = "Cursor",
            Validate = nameof(HasSelection), Tooltip = "Log how many items are selected")]
        public static void CountSelected()
        {
            Debug.Log($"[SampleKits] {Selection.Objects.Length} item(s) selected, {Selection.Actors.Count} actor(s)");
        }

        [ToolValidator]
        public static ToolUsability HasSelection() => Selection.Objects.Length > 0 ? ToolUsability.Usable : ToolUsability.Unusable;
    }
}
