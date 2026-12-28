namespace xg.SampleKits.DLCFun
{
    // The levels this kit adds to the rolling ball game, in order, as scene GUIDs. The game's GameRunner looks this class up
    // by name, so the game itself doesn't need the kit: without it, it ends after its own level.
    public static class LevelPack
    {
        public static readonly string[] Levels =
        {
            "638224054a525276a2c32ae28b681188", // Scenes/Level2.xcs
        };

        // What the menus call them.
        public static readonly string[] Names =
        {
            "Sky Factory",
        };
    }
}
