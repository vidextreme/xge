using xg;

namespace SampleGame
{
    // Game-wide hooks without an actor. Any static method marked [GameInit] runs when the project's scripts load,
    // [GameUpdate] (float deltaTime) runs every frame of play, and [GameShutdown] runs when the scripts unload.
    // A hot reload calls [GameUnload] and [GameReload] methods instead of Shutdown and Init, when there are any.
    public static class Hello
    {
        private static float _played;
        private static bool _reported;

        [GameInit]
        public static void Init()
        {
            Debug.Log("[Project] SampleGame initialized");
        }

        [GameUpdate]
        public static void Update(float deltaTime)
        {
            _played += deltaTime;
            if (!_reported && _played >= 2.0f)
            {
                _reported = true;
                Debug.Log($"[Project] SampleGame has played for {_played:F1} s");
            }
        }

        [GameShutdown]
        public static void Shutdown()
        {
            Debug.Log("[Project] SampleGame shut down");
        }
    }
}
